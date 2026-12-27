using JiaoLongWebPanel.Models;
using Microsoft.Extensions.Options;

namespace JiaoLongWebPanel.Services;

public sealed class HardwareControlService
{
    private readonly PanelOptions _options;
    private readonly WmiProtocol _wmi;
    private readonly ILogger<HardwareControlService> _logger;
    private readonly object _stateLock = new();
    private DeviceControlState _state = new();

    public HardwareControlService(
        IOptions<PanelOptions> options,
        WmiProtocol wmi,
        ILogger<HardwareControlService> logger)
    {
        _options = options.Value;
        _wmi = wmi;
        _logger = logger;
        RefreshFromHardware();
    }

    public DeviceControlState GetStateSnapshot()
    {
        lock (_stateLock)
        {
            return _state;
        }
    }

    public DeviceControlState RefreshFromHardware()
    {
        if (_options.MockMode)
        {
            lock (_stateLock)
            {
                _state = _state with { WmiAvailable = true, AcType = "dc", LastError = null };
                return _state;
            }
        }

        var perfRes = _wmi.GetByte(WmiMethodName.SystemPerMode);
        var gpuRes = _wmi.GetByte(WmiMethodName.GPUMode);
        var fanRes = _wmi.GetByte(WmiMethodName.MaxFanSpeedSwitch);
        var logoRes = _wmi.GetByte(WmiMethodName.Ambientlight);
        var fnRes = _wmi.GetByte(WmiMethodName.FnLock);
        var tpRes = _wmi.GetByte(WmiMethodName.TPLock);
        var kbModeRes = _wmi.GetByte(WmiMethodName.RGBKeyboardMode);
        var kbBrightRes = _wmi.GetByte(WmiMethodName.RGBKeyboardBrightness);
        var kbColorRes = _wmi.GetRgbColor();
        var acRes = _wmi.GetByte(WmiMethodName.SystemAcType);

        lock (_stateLock)
        {
            _state = _state with
            {
                PerformanceMode = perfRes.Success ? MapPerMode(perfRes.Value) : _state.PerformanceMode,
                GpuMode = gpuRes.Success ? MapGpuMode(gpuRes.Value) : _state.GpuMode,
                MaxFan = fanRes.Success ? fanRes.Value == (byte)WmiResultState.On : _state.MaxFan,
                LogoLight = logoRes.Success ? logoRes.Value == (byte)WmiResultState.On : _state.LogoLight,
                FnLock = fnRes.Success ? fnRes.Value == (byte)WmiResultState.On : _state.FnLock,
                TpLock = tpRes.Success ? tpRes.Value == (byte)WmiResultState.On : _state.TpLock,
                KeyboardMode = kbModeRes.Success ? MapKeyboardMode(kbModeRes.Value) : _state.KeyboardMode,
                KeyboardBrightness = kbBrightRes.Success ? Math.Clamp((int)kbBrightRes.Value, 0, 4) : _state.KeyboardBrightness,
                KeyboardColor = kbColorRes.Success ? new RgbColor(kbColorRes.R, kbColorRes.G, kbColorRes.B) : _state.KeyboardColor,
                AcType = acRes.Success ? MapAcType(acRes.Value) : _state.AcType,
                WmiAvailable = _wmi.WmiAvailable,
                LastError = _wmi.LastError
            };
            return _state;
        }
    }

    public ControlActionResult SetPerformanceMode(string mode)
    {
        var normalized = mode.Trim().ToLowerInvariant();
        WmiSystemPerMode? wmiMode = normalized switch
        {
            "balance" => WmiSystemPerMode.BalanceMode,
            "performance" => WmiSystemPerMode.PerformanceMode,
            "quiet" => WmiSystemPerMode.QuietMode,
            _ => null
        };

        if (wmiMode is null)
        {
            return new ControlActionResult(false, "不支持的性能模式，仅允许 quiet / balance / performance。", GetStateSnapshot());
        }

        if (!_options.MockMode)
        {
            var res = _wmi.SetByte(WmiMethodName.SystemPerMode, (byte)wmiMode.Value);
            if (!res.Success)
            {
                return Fail(res.Error ?? "设置性能模式失败。");
            }
        }

        lock (_stateLock)
        {
            _state = _state with { PerformanceMode = normalized, LastError = null };
            return new ControlActionResult(true, $"性能模式已切换为 {normalized}", _state);
        }
    }

    public ControlActionResult SetMaxFan(bool enabled)
    {
        if (!_options.MockMode)
        {
            var res = _wmi.SetByte(WmiMethodName.MaxFanSpeedSwitch, enabled ? (byte)WmiResultState.On : (byte)WmiResultState.Off);
            if (!res.Success)
            {
                return Fail(res.Error ?? "设置强冷开关失败。");
            }
        }

        lock (_stateLock)
        {
            _state = _state with { MaxFan = enabled, LastError = null };
            return new ControlActionResult(true, enabled ? "已开启强冷风扇" : "已关闭强冷风扇", _state);
        }
    }

    public ControlActionResult SetLogoLight(bool enabled)
    {
        if (!_options.MockMode)
        {
            var res = _wmi.SetByte(WmiMethodName.Ambientlight, enabled ? (byte)WmiResultState.On : (byte)WmiResultState.Off);
            if (!res.Success)
            {
                return Fail(res.Error ?? "设置 Logo 氛围灯失败。");
            }
        }

        lock (_stateLock)
        {
            _state = _state with { LogoLight = enabled, LastError = null };
            return new ControlActionResult(true, enabled ? "已开启 Logo 灯" : "已关闭 Logo 灯", _state);
        }
    }

    public ControlActionResult SetLocks(LocksRequest request)
    {
        if (request.FnLock is null && request.TpLock is null)
        {
            return new ControlActionResult(false, "请至少指定 fnLock 或 tpLock。", GetStateSnapshot());
        }

        if (!_options.MockMode)
        {
            if (request.FnLock is bool fn)
            {
                var res = _wmi.SetByte(WmiMethodName.FnLock, fn ? (byte)WmiResultState.On : (byte)WmiResultState.Off);
                if (!res.Success) return Fail(res.Error ?? "设置 Fn 锁失败。");
            }

            if (request.TpLock is bool tp)
            {
                var res = _wmi.SetByte(WmiMethodName.TPLock, tp ? (byte)WmiResultState.On : (byte)WmiResultState.Off);
                if (!res.Success) return Fail(res.Error ?? "设置触控板锁失败。");
            }
        }

        lock (_stateLock)
        {
            _state = _state with
            {
                FnLock = request.FnLock ?? _state.FnLock,
                TpLock = request.TpLock ?? _state.TpLock,
                LastError = null
            };
            return new ControlActionResult(true, "锁定状态已更新", _state);
        }
    }

    public ControlActionResult SetKeyboard(KeyboardRequest request)
    {
        string? normalizedMode = null;
        if (request.Mode is not null)
        {
            normalizedMode = request.Mode.Trim().ToLowerInvariant();
            WmiRgbKeyboardMode? wmiKbMode = normalizedMode switch
            {
                "off" => WmiRgbKeyboardMode.ModeOff,
                "cyclic" => WmiRgbKeyboardMode.ModeRgbAutoCyclic,
                "fixed" => WmiRgbKeyboardMode.ModeRgbFixedMode,
                _ => null
            };
            if (wmiKbMode is null)
            {
                return new ControlActionResult(false, "键盘模式仅支持 off / cyclic / fixed。", GetStateSnapshot());
            }

            if (!_options.MockMode)
            {
                var res = _wmi.SetByte(WmiMethodName.RGBKeyboardMode, (byte)wmiKbMode.Value);
                if (!res.Success) return Fail(res.Error ?? "设置键盘模式失败。");
            }
        }

        int? clampedBrightness = null;
        if (request.Brightness is int b)
        {
            clampedBrightness = Math.Clamp(b, 0, 4);
            if (!_options.MockMode)
            {
                var res = _wmi.SetByte(WmiMethodName.RGBKeyboardBrightness, (byte)clampedBrightness.Value);
                if (!res.Success) return Fail(res.Error ?? "设置键盘亮度失败。");
            }
        }

        if (request.Color is not null)
        {
            if (!_options.MockMode)
            {
                var res = _wmi.SetRgbKeyboardColor(request.Color.R, request.Color.G, request.Color.B);
                if (!res.Success) return Fail(res.Error ?? "设置键盘颜色失败。");
            }
            normalizedMode ??= "fixed";
        }

        lock (_stateLock)
        {
            _state = _state with
            {
                KeyboardMode = normalizedMode ?? _state.KeyboardMode,
                KeyboardBrightness = clampedBrightness ?? _state.KeyboardBrightness,
                KeyboardColor = request.Color ?? _state.KeyboardColor,
                LastError = null
            };
            return new ControlActionResult(true, "键盘灯效已更新", _state);
        }
    }

    public ControlActionResult SetGpuMode(string mode)
    {
        var normalized = mode.Trim().ToLowerInvariant();
        WmiGpuMode? wmiGpu = normalized switch
        {
            "hybrid" => WmiGpuMode.HybridMode,
            "discrete" => WmiGpuMode.DiscreteMode,
            _ => null
        };

        if (wmiGpu is null)
        {
            return new ControlActionResult(false, "显卡模式仅支持 hybrid / discrete。", GetStateSnapshot());
        }

        if (!_options.MockMode)
        {
            var res = _wmi.SetByte(WmiMethodName.GPUMode, (byte)wmiGpu.Value);
            if (!res.Success) return Fail(res.Error ?? "设置显卡模式失败。");
        }

        _logger.LogInformation("GPU mode WMI flag updated to {Mode} (manual reboot required).", normalized);

        lock (_stateLock)
        {
            _state = _state with
            {
                GpuMode = normalized,
                PendingRebootForGpuMode = true,
                LastError = null
            };
            return new ControlActionResult(
                true,
                $"显卡模式已切换为 {(normalized == "discrete" ? "独显直连" : "混合输出")}，请保存工作后手动重启电脑生效。",
                _state);
        }
    }

    private ControlActionResult Fail(string message)
    {
        lock (_stateLock)
        {
            _state = _state with { WmiAvailable = _wmi.WmiAvailable, LastError = message };
            return new ControlActionResult(false, message, _state);
        }
    }

    private static string MapPerMode(byte value) => value switch
    {
        (byte)WmiSystemPerMode.BalanceMode => "balance",
        (byte)WmiSystemPerMode.PerformanceMode => "performance",
        (byte)WmiSystemPerMode.QuietMode => "quiet",
        _ => "unknown"
    };

    private static string MapGpuMode(byte value) => value switch
    {
        (byte)WmiGpuMode.HybridMode => "hybrid",
        (byte)WmiGpuMode.DiscreteMode => "discrete",
        _ => "unknown"
    };

    private static string MapKeyboardMode(byte value) => value switch
    {
        (byte)WmiRgbKeyboardMode.ModeOff => "off",
        (byte)WmiRgbKeyboardMode.ModeRgbAutoCyclic => "cyclic",
        (byte)WmiRgbKeyboardMode.ModeRgbFixedMode => "fixed",
        (byte)WmiRgbKeyboardMode.ModeCustomColors => "custom",
        _ => "unknown"
    };

    private static string MapAcType(byte value) => value switch
    {
        (byte)WmiSystemAcType.TypeC => "typec",
        (byte)WmiSystemAcType.CircularHole => "dc",
        _ => "unknown"
    };
}
