using System.Text;
using System.Text.Json;
using JiaoLongWebPanel.Models;
using Microsoft.Extensions.Options;

namespace JiaoLongWebPanel.Services;

public sealed class FanCurveService : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly PanelOptions _options;
    private readonly TelemetryService _telemetry;
    private readonly WmiProtocol _wmi;
    private readonly ILogger<FanCurveService> _logger;
    private readonly string _configPath;
    private readonly object _lock = new();

    private FanCurveConfig _config = new();
    private double _activeTempC;
    private int _targetRpm;
    private int _lastAppliedRpm = -1;
    private double _lastTriggerTempC = -999;
    private bool _watchdogTriggered;
    private long _lastAppliedAtMs;
    private string? _lastError;

    public FanCurveService(
        IOptions<PanelOptions> options,
        TelemetryService telemetry,
        WmiProtocol wmi,
        IHostEnvironment env,
        ILogger<FanCurveService> logger)
    {
        _options = options.Value;
        _telemetry = telemetry;
        _wmi = wmi;
        _logger = logger;
        _configPath = Path.Combine(env.ContentRootPath, "panel-fancurve.json");
        LoadConfig();
    }

    public FanCurveRuntimeStatus GetStatus()
    {
        lock (_lock)
        {
            return BuildStatusLocked();
        }
    }

    public FanCurveActionResult UpdateConfig(FanCurveConfig incoming)
    {
        var validationError = ValidateConfig(incoming, out var normalized);
        if (validationError is not null)
        {
            return new FanCurveActionResult(false, validationError, GetStatus());
        }

        lock (_lock)
        {
            bool wasEnabled = _config.Enabled;
            _config = normalized;
            _lastTriggerTempC = -999;
            _lastAppliedRpm = -1;
            _lastError = null;
            SaveConfigLocked();

            if (wasEnabled && !normalized.Enabled)
            {
                ReleaseHardwareFanControlLocked();
            }
        }

        if (normalized.Enabled)
        {
            EvaluateAndApplyOnce();
        }

        return new FanCurveActionResult(
            true,
            normalized.Enabled ? "自定义 7 点风扇曲线已启用并托管" : "风扇曲线配置已保存（未启用）",
            GetStatus());
    }

    public FanCurveActionResult SetEnabled(bool enabled)
    {
        FanCurveConfig next;
        lock (_lock)
        {
            next = _config with { Enabled = enabled };
        }
        return UpdateConfig(next);
    }

    public FanCurveActionResult ImportFromAppMachineInfo()
    {
        try
        {
            var appInfoPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "AppMachineInfo"));
            if (!File.Exists(appInfoPath))
            {
                appInfoPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "AppMachineInfo"));
            }

            if (!File.Exists(appInfoPath))
            {
                return new FanCurveActionResult(false, "未找到原控制中心配置文件 AppMachineInfo。", GetStatus());
            }

            var lines = File.ReadAllLines(appInfoPath);
            if (lines.Length < 15)
            {
                return new FanCurveActionResult(false, "AppMachineInfo 行数不足，无法读取第 15 行曲线档位。", GetStatus());
            }

            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(lines[14].Trim()));
            var parts = decoded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 7)
            {
                return new FanCurveActionResult(false, $"解析曲线档位失败：{decoded}", GetStatus());
            }

            var defaultTemps = new[] { 40, 50, 60, 70, 78, 85, 92 };
            var importedPoints = new List<FanCurvePoint>(7);
            for (int i = 0; i < 7; i++)
            {
                int rpm = int.TryParse(parts[i], out var parsed) ? Math.Clamp(parsed, 2200, 5800) : 3000;
                importedPoints.Add(new FanCurvePoint(defaultTemps[i], rpm));
            }

            FanCurveConfig next;
            lock (_lock)
            {
                next = _config with { Points = importedPoints };
            }

            return UpdateConfig(next);
        }
        catch (Exception ex)
        {
            return new FanCurveActionResult(false, $"导入 AppMachineInfo 失败: {ex.Message}", GetStatus());
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                EvaluateAndApplyOnce();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Fan curve control loop error.");
            }
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_config.Enabled)
            {
                ReleaseHardwareFanControlLocked();
            }
        }
        return base.StopAsync(cancellationToken);
    }

    private void EvaluateAndApplyOnce()
    {
        var snap = _telemetry.LatestSnapshot;
        lock (_lock)
        {
            double temp = _config.SensorSource switch
            {
                "cpu" => snap.Cpu.TemperatureC,
                "gpu" => snap.Gpu.TemperatureC,
                _ => Math.Max(snap.Cpu.TemperatureC, snap.Gpu.TemperatureC)
            };
            _activeTempC = Math.Round(temp, 1);

            if (!_config.Enabled)
            {
                _watchdogTriggered = false;
                _targetRpm = 0;
                return;
            }

            bool emergency = temp >= _config.EmergencyTempC;
            _watchdogTriggered = emergency;

            int desiredRpm = emergency ? 5800 : InterpolateRpm(_config.Points, temp);
            desiredRpm = Math.Clamp((int)(Math.Round(desiredRpm / 100.0) * 100), 2200, 5800);
            _targetRpm = desiredRpm;

            bool tempMovedEnough = Math.Abs(temp - _lastTriggerTempC) >= _config.HysteresisC;
            bool rpmChangedEnough = _lastAppliedRpm < 0 || Math.Abs(desiredRpm - _lastAppliedRpm) >= 100;

            if (!emergency && !tempMovedEnough && !rpmChangedEnough)
            {
                return;
            }

            if (emergency && _lastAppliedRpm == 5800)
            {
                return;
            }

            if (ApplyHardwareFanRpmLocked(desiredRpm))
            {
                _lastAppliedRpm = desiredRpm;
                _lastTriggerTempC = temp;
                _lastAppliedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
        }
    }

    private bool ApplyHardwareFanRpmLocked(int rpm)
    {
        if (_options.MockMode)
        {
            _lastError = null;
            return true;
        }

        // Align with DynamicsetFanSpeed from original control center.
        var mode = rpm switch
        {
            < 3500 => WmiSystemPerMode.QuietMode,
            < 5000 => WmiSystemPerMode.BalanceMode,
            _ => WmiSystemPerMode.PerformanceMode
        };

        var switchRes = _wmi.SetByte(WmiMethodName.MaxFanSpeedSwitch, (byte)WmiResultState.On);
        if (!switchRes.Success)
        {
            _lastError = switchRes.Error ?? "开启自定义风扇开关失败";
            return false;
        }

        var modeRes = _wmi.SetByte(WmiMethodName.SystemPerMode, (byte)mode);
        if (!modeRes.Success)
        {
            _lastError = modeRes.Error ?? "同步风扇档位模式失败";
            return false;
        }

        byte level = (byte)Math.Clamp(rpm / 100, 22, 58);
        var speedRes = _wmi.SetByte(WmiMethodName.MaxFanSpeed, level);
        if (!speedRes.Success)
        {
            _lastError = speedRes.Error ?? "下发风扇转速失败";
            return false;
        }

        _lastError = null;
        return true;
    }

    private void ReleaseHardwareFanControlLocked()
    {
        _targetRpm = 0;
        _lastAppliedRpm = -1;
        _watchdogTriggered = false;

        if (_options.MockMode)
        {
            return;
        }

        var res = _wmi.SetByte(WmiMethodName.MaxFanSpeedSwitch, (byte)WmiResultState.Off);
        if (!res.Success)
        {
            _lastError = res.Error;
        }
    }

    private static int InterpolateRpm(IReadOnlyList<FanCurvePoint> points, double tempC)
    {
        if (points.Count == 0) return 3000;
        if (tempC <= points[0].TempC) return points[0].Rpm;
        if (tempC >= points[^1].TempC) return points[^1].Rpm;

        for (int i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            if (tempC >= a.TempC && tempC <= b.TempC)
            {
                if (b.TempC == a.TempC) return b.Rpm;
                double ratio = (tempC - a.TempC) / (b.TempC - a.TempC);
                return (int)Math.Round(a.Rpm + (b.Rpm - a.Rpm) * ratio);
            }
        }

        return points[^1].Rpm;
    }

    private static string? ValidateConfig(FanCurveConfig incoming, out FanCurveConfig normalized)
    {
        normalized = incoming;
        if (incoming.Points is null || incoming.Points.Count != 7)
        {
            return "风扇曲线必须包含精确 7 个温度-转速节点。";
        }

        var source = incoming.SensorSource?.Trim().ToLowerInvariant() ?? "max";
        if (source is not ("max" or "cpu" or "gpu"))
        {
            return "温控传感器源仅支持 max / cpu / gpu。";
        }

        var sorted = incoming.Points.OrderBy(p => p.TempC).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            var p = sorted[i];
            if (p.TempC < 30 || p.TempC > 100)
            {
                return $"节点温度必须在 30~100℃ 之间（当前第 {i + 1} 点为 {p.TempC}℃）。";
            }
            if (p.Rpm < 2200 || p.Rpm > 5800)
            {
                return $"节点转速必须在 2200~5800 RPM 之间（当前第 {i + 1} 点为 {p.Rpm} RPM）。";
            }
            if (i > 0 && p.TempC <= sorted[i - 1].TempC)
            {
                return "7 个节点的温度必须严格递增。";
            }
        }

        normalized = incoming with
        {
            SensorSource = source,
            HysteresisC = Math.Clamp(incoming.HysteresisC, 1, 5),
            EmergencyTempC = Math.Clamp(incoming.EmergencyTempC, 90, 100),
            Points = sorted
        };
        return null;
    }

    private FanCurveRuntimeStatus BuildStatusLocked() => new()
    {
        Config = _config,
        ActiveTempC = _activeTempC,
        TargetRpm = _targetRpm,
        WatchdogTriggered = _watchdogTriggered,
        LastAppliedAtMs = _lastAppliedAtMs,
        LastError = _lastError
    };

    private void LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var loaded = JsonSerializer.Deserialize<FanCurveConfig>(File.ReadAllText(_configPath), JsonOptions);
                if (loaded is not null && ValidateConfig(loaded, out var valid) is null)
                {
                    // Always start disabled on boot unless user explicitly turns it on or applies a profile,
                    // or keep saved points with Enabled = false for safety if desired. Keep Enabled as saved only in mock/explicit config?
                    // Safer: preserve points/settings, keep Enabled as saved.
                    _config = valid;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to load fan curve config.");
        }
    }

    private void SaveConfigLocked()
    {
        try
        {
            File.WriteAllText(_configPath, JsonSerializer.Serialize(_config, JsonOptions));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to save fan curve config.");
        }
    }
}
