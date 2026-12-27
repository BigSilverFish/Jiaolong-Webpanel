using System.Text.Json;
using JiaoLongWebPanel.Models;

namespace JiaoLongWebPanel.Services;

public sealed class ProfileService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly IReadOnlyList<SceneProfile> BuiltInProfiles = new[]
    {
        new SceneProfile
        {
            Id = "builtin-quiet",
            Name = "深夜静音",
            Description = "安静模式 + 低转速平滑曲线 + 限制功耗 35W + 关闭 Turbo",
            BuiltIn = true,
            PerformanceMode = "quiet",
            MaxFan = false,
            LogoLight = false,
            FanCurve = new FanCurveConfig
            {
                Enabled = true,
                SensorSource = "max",
                HysteresisC = 3,
                EmergencyTempC = 95,
                Points = new[]
                {
                    new FanCurvePoint(40, 2200),
                    new FanCurvePoint(52, 2300),
                    new FanCurvePoint(64, 2500),
                    new FanCurvePoint(74, 2900),
                    new FanCurvePoint(82, 3400),
                    new FanCurvePoint(88, 4200),
                    new FanCurvePoint(94, 5400)
                }
            },
            Cpu = new CpuTuningState
            {
                ShortPowerWatts = 40,
                LongPowerWatts = 35,
                TempWallC = 85,
                CurveOptimizerAllCore = -10,
                TurboBoostEnabled = false,
                MaxCpuClockMhz = 0,
                PowerOverlay = "min"
            },
            Gpu = new GpuTuningState
            {
                CoreOffsetMhz = 0,
                MemoryOffsetMhz = 0,
                MaxClockMhz = 1500
            }
        },
        new SceneProfile
        {
            Id = "builtin-balance",
            Name = "平衡日常",
            Description = "平衡模式 + 自动温控 + 正常 Turbo + 解除锁频",
            BuiltIn = true,
            PerformanceMode = "balance",
            MaxFan = false,
            LogoLight = true,
            FanCurve = new FanCurveConfig
            {
                Enabled = false,
                SensorSource = "max",
                HysteresisC = 2,
                EmergencyTempC = 95,
                Points = new FanCurveConfig().Points
            },
            Cpu = new CpuTuningState
            {
                ShortPowerWatts = 65,
                LongPowerWatts = 55,
                TempWallC = 95,
                CurveOptimizerAllCore = 0,
                TurboBoostEnabled = true,
                MaxCpuClockMhz = 0,
                PowerOverlay = "balanced"
            },
            Gpu = new GpuTuningState
            {
                CoreOffsetMhz = 0,
                MemoryOffsetMhz = 0,
                MaxClockMhz = 0
            }
        },
        new SceneProfile
        {
            Id = "builtin-gaming",
            Name = "3A 满血",
            Description = "狂飙模式 + 激进 7 点散热曲线 + CPU 85W/CO-15 + GPU 轻度超频",
            BuiltIn = true,
            PerformanceMode = "performance",
            MaxFan = false,
            LogoLight = true,
            FanCurve = new FanCurveConfig
            {
                Enabled = true,
                SensorSource = "max",
                HysteresisC = 2,
                EmergencyTempC = 95,
                Points = new[]
                {
                    new FanCurvePoint(40, 2600),
                    new FanCurvePoint(50, 3100),
                    new FanCurvePoint(60, 3700),
                    new FanCurvePoint(70, 4400),
                    new FanCurvePoint(78, 5000),
                    new FanCurvePoint(85, 5500),
                    new FanCurvePoint(92, 5800)
                }
            },
            Cpu = new CpuTuningState
            {
                ShortPowerWatts = 95,
                LongPowerWatts = 85,
                TempWallC = 95,
                CurveOptimizerAllCore = -15,
                TurboBoostEnabled = true,
                MaxCpuClockMhz = 0,
                PowerOverlay = "max"
            },
            Gpu = new GpuTuningState
            {
                CoreOffsetMhz = 120,
                MemoryOffsetMhz = 300,
                MaxClockMhz = 0
            }
        }
    };

    private readonly HardwareControlService _control;
    private readonly FanCurveService _fanCurve;
    private readonly TuningService _tuning;
    private readonly ILogger<ProfileService> _logger;
    private readonly string _filePath;
    private readonly object _lock = new();
    private List<SceneProfile> _customProfiles = new();

    public ProfileService(
        HardwareControlService control,
        FanCurveService fanCurve,
        TuningService tuning,
        IHostEnvironment env,
        ILogger<ProfileService> logger)
    {
        _control = control;
        _fanCurve = fanCurve;
        _tuning = tuning;
        _logger = logger;
        _filePath = Path.Combine(env.ContentRootPath, "panel-profiles.json");
        LoadCustomProfiles();
    }

    public IReadOnlyList<SceneProfile> ListProfiles()
    {
        lock (_lock)
        {
            return BuiltInProfiles.Concat(_customProfiles).ToList();
        }
    }

    public (bool Success, string Message, SceneProfile? Profile) SaveCurrentAsProfile(CreateProfileRequest req)
    {
        var name = req.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return (false, "预设名称不能为空。", null);
        }

        var dev = _control.GetStateSnapshot();
        var fan = _fanCurve.GetStatus().Config;
        var tune = _tuning.GetState();

        var profile = new SceneProfile
        {
            Id = $"custom-{Guid.NewGuid():N}"[..16],
            Name = name,
            Description = string.IsNullOrWhiteSpace(req.Description)
                ? $"{dev.PerformanceMode} · 风扇曲线{(fan.Enabled ? "开" : "关")} · GPU +{tune.Gpu.CoreOffsetMhz}/+{tune.Gpu.MemoryOffsetMhz}"
                : req.Description.Trim(),
            BuiltIn = false,
            PerformanceMode = dev.PerformanceMode is "quiet" or "balance" or "performance" ? dev.PerformanceMode : "balance",
            MaxFan = dev.MaxFan,
            LogoLight = dev.LogoLight,
            FanCurve = fan,
            Cpu = tune.Cpu,
            Gpu = tune.Gpu
        };

        lock (_lock)
        {
            _customProfiles.Add(profile);
            SaveCustomProfilesLocked();
        }

        return (true, $"已保存预设「{profile.Name}」", profile);
    }

    public (bool Success, string Message) DeleteProfile(string id)
    {
        lock (_lock)
        {
            var idx = _customProfiles.FindIndex(p => p.Id == id);
            if (idx < 0)
            {
                return (false, "未找到该自定义预设（内置预设不可删除）。");
            }
            var removed = _customProfiles[idx];
            _customProfiles.RemoveAt(idx);
            SaveCustomProfilesLocked();
            return (true, $"已删除预设「{removed.Name}」");
        }
    }

    public ProfileApplyResult? ApplyProfile(string id)
    {
        var profile = ListProfiles().FirstOrDefault(p => p.Id == id);
        if (profile is null)
        {
            return null;
        }

        var messages = new List<string>();
        bool ok = true;

        var perfRes = _control.SetPerformanceMode(profile.PerformanceMode);
        if (!perfRes.Success) { ok = false; messages.Add(perfRes.Message); }

        var logoRes = _control.SetLogoLight(profile.LogoLight);
        if (!logoRes.Success) { ok = false; messages.Add(logoRes.Message); }

        if (!profile.FanCurve.Enabled)
        {
            _control.SetMaxFan(profile.MaxFan);
        }

        var fanRes = _fanCurve.UpdateConfig(profile.FanCurve);
        if (!fanRes.Success) { ok = false; messages.Add(fanRes.Message); }

        var cpuRes = _tuning.ApplyCpuTuning(new CpuTuningRequest(
            profile.Cpu.ShortPowerWatts,
            profile.Cpu.LongPowerWatts,
            profile.Cpu.TempWallC,
            profile.Cpu.CurveOptimizerAllCore,
            profile.Cpu.TurboBoostEnabled,
            profile.Cpu.MaxCpuClockMhz,
            profile.Cpu.PowerOverlay));
        if (!cpuRes.Success) { ok = false; messages.Add(cpuRes.Message); }

        var gpuRes = _tuning.ApplyGpuTuning(new GpuTuningRequest(
            profile.Gpu.CoreOffsetMhz,
            profile.Gpu.MemoryOffsetMhz,
            profile.Gpu.MaxClockMhz));
        if (!gpuRes.Success) { ok = false; messages.Add(gpuRes.Message); }

        return new ProfileApplyResult(
            ok,
            ok ? $"已一键切换预设「{profile.Name}」" : $"预设「{profile.Name}」部分生效：{string.Join("；", messages)}",
            profile,
            _control.GetStateSnapshot(),
            _fanCurve.GetStatus(),
            _tuning.GetState());
    }

    private void LoadCustomProfiles()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var list = JsonSerializer.Deserialize<List<SceneProfile>>(File.ReadAllText(_filePath), JsonOptions);
                if (list is not null)
                {
                    _customProfiles = list.Select(p => p with { BuiltIn = false }).ToList();
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to load custom profiles.");
        }
    }

    private void SaveCustomProfilesLocked()
    {
        try
        {
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_customProfiles, JsonOptions));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to save custom profiles.");
        }
    }
}
