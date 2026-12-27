using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using JiaoLongWebPanel.Models;
using Microsoft.Extensions.Options;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;

namespace JiaoLongWebPanel.Services;

public sealed class TuningService
{
    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerGetActiveScheme(nint rootPowerKey, ref nint schemeGuid);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint PowerSetActiveScheme(nint rootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint hMem);

    private readonly PanelOptions _options;
    private readonly WmiProtocol _wmi;
    private readonly FanCurveService _fanCurve;
    private readonly HardwareControlService _control;
    private readonly ILogger<TuningService> _logger;
    private readonly object _lock = new();

    private CpuTuningState _cpu = new();
    private GpuTuningState _gpu = new();
    private bool _nvApiAvailable;
    private bool _smuAvailable;
    private bool _smuInitializedAttempted;
    private MethodInfo? _smuApplyMethod;
    private string? _lastError;

    public TuningService(
        IOptions<PanelOptions> options,
        WmiProtocol wmi,
        FanCurveService fanCurve,
        HardwareControlService control,
        ILogger<TuningService> logger)
    {
        _options = options.Value;
        _wmi = wmi;
        _fanCurve = fanCurve;
        _control = control;
        _logger = logger;

        ProbeCapabilities();
    }

    public TuningState GetState()
    {
        lock (_lock)
        {
            return BuildStateLocked();
        }
    }

    private void ProbeCapabilities()
    {
        if (_options.MockMode)
        {
            _nvApiAvailable = true;
            _smuAvailable = true;
            return;
        }

        try
        {
            var gpus = PhysicalGPU.GetPhysicalGPUs();
            _nvApiAvailable = gpus is { Length: > 0 };
        }
        catch
        {
            _nvApiAvailable = false;
        }
    }

    public TuningActionResult ApplyCpuTuning(CpuTuningRequest req)
    {
        if (req.ShortPowerWatts is int spl && (spl < 20 || spl > 120))
            return Reject("短时功耗墙 (SPL) 必须在 20~120 W 之间。");
        if (req.LongPowerWatts is int fppt && (fppt < 20 || fppt > 120))
            return Reject("长时功耗墙 (FPPT) 必须在 20~120 W 之间。");
        if (req.TempWallC is int tw && (tw < 20 || tw > 105))
            return Reject("CPU 温度墙必须在 20~105℃ 之间。");
        if (req.CurveOptimizerAllCore is int co && (co < -50 || co > 0))
            return Reject("Curve Optimizer 全核降压必须在 -50~0 之间。");
        if (req.MaxCpuClockMhz is int maxClk && maxClk != 0 && (maxClk < 1500 || maxClk > 5400))
            return Reject("CPU 最大频率限制必须为 0（不限）或 1500~5400 MHz。");

        string? normalizedOverlay = null;
        if (req.PowerOverlay is not null)
        {
            normalizedOverlay = req.PowerOverlay.Trim().ToLowerInvariant();
            if (normalizedOverlay is not ("min" or "balanced" or "max"))
                return Reject("电源覆盖模式仅支持 min / balanced / max。");
        }

        var warnings = new List<string>();

        if (!_options.MockMode)
        {
            if (req.ShortPowerWatts is int splVal)
            {
                var res = _wmi.SetBytes(WmiMethodName.CPUPower, new byte[] { 2, (byte)splVal });
                if (!res.Success) warnings.Add($"SPL 写入失败: {res.Error}");
            }

            if (req.LongPowerWatts is int fpptVal)
            {
                var res = _wmi.SetBytes(WmiMethodName.CPUPower, new byte[] { 3, (byte)fpptVal });
                if (!res.Success) warnings.Add($"FPPT 写入失败: {res.Error}");
            }

            if (req.TempWallC is int twVal)
            {
                var res = _wmi.SetBytes(WmiMethodName.CPUPower, new byte[] { 4, (byte)twVal });
                if (!res.Success) warnings.Add($"WMI 温墙写入失败: {res.Error}");
                TryApplySmuSetting("tctl-temp", (uint)twVal, warnings);
                TryApplySmuSetting("cHTC-temp", (uint)twVal, warnings);
            }

            if (req.CurveOptimizerAllCore is int coVal)
            {
                uint smuArg = unchecked((uint)(0x100000 + coVal));
                if (!TryApplySmuSetting("set-coall", smuArg, warnings))
                {
                    return Fail(string.Join("；", warnings));
                }
            }

            if (req.TurboBoostEnabled is bool turbo)
            {
                if (!TrySetPowerCfgTurbo(turbo, out var err))
                    warnings.Add(err!);
            }

            if (req.MaxCpuClockMhz is int clk)
            {
                if (!TrySetPowerCfgMaxClock(clk, out var err))
                    warnings.Add(err!);
            }

            if (normalizedOverlay is not null)
            {
                if (!TrySetPowerOverlay(normalizedOverlay, out var err))
                    warnings.Add(err!);
            }
        }

        lock (_lock)
        {
            _cpu = _cpu with
            {
                ShortPowerWatts = req.ShortPowerWatts ?? _cpu.ShortPowerWatts,
                LongPowerWatts = req.LongPowerWatts ?? _cpu.LongPowerWatts,
                TempWallC = req.TempWallC ?? _cpu.TempWallC,
                CurveOptimizerAllCore = req.CurveOptimizerAllCore ?? _cpu.CurveOptimizerAllCore,
                TurboBoostEnabled = req.TurboBoostEnabled ?? _cpu.TurboBoostEnabled,
                MaxCpuClockMhz = req.MaxCpuClockMhz ?? _cpu.MaxCpuClockMhz,
                PowerOverlay = normalizedOverlay ?? _cpu.PowerOverlay
            };
            _lastError = warnings.Count > 0 ? string.Join("；", warnings) : null;
        }

        if (warnings.Count > 0)
        {
            return new TuningActionResult(false, string.Join("；", warnings), GetState());
        }

        return new TuningActionResult(true, "CPU 调校参数已应用", GetState());
    }

    public TuningActionResult ApplyGpuTuning(GpuTuningRequest req)
    {
        if (req.CoreOffsetMhz is int core && (core < 0 || core > 250))
            return Reject("GPU 核心超频偏移必须在 0~250 MHz 之间。");
        if (req.MemoryOffsetMhz is int mem && (mem < 0 || mem > 1000))
            return Reject("GPU 显存超频偏移必须在 0~1000 MHz 之间。");
        if (req.MaxClockMhz is int clk && clk != 0 && (clk < 400 || clk > 4000))
            return Reject("GPU 频率上限必须为 0（解除锁频）或 400~4000 MHz。");

        int nextCore = req.CoreOffsetMhz ?? _gpu.CoreOffsetMhz;
        int nextMem = req.MemoryOffsetMhz ?? _gpu.MemoryOffsetMhz;
        int nextMaxClk = req.MaxClockMhz ?? _gpu.MaxClockMhz;

        if (!_options.MockMode)
        {
            if (req.CoreOffsetMhz is not null || req.MemoryOffsetMhz is not null)
            {
                if (!TrySetNvClocks(nextCore, nextMem, out var nvErr))
                {
                    return Fail(nvErr!);
                }
            }

            if (req.MaxClockMhz is int limitMhz)
            {
                var cmd = limitMhz > 0 ? $"-lgc 0,{limitMhz}" : "-rgc";
                var (ok, output) = RunProcess("nvidia-smi", cmd, 6000);
                if (!ok)
                {
                    return Fail($"nvidia-smi 锁频失败: {output}");
                }
            }
        }

        lock (_lock)
        {
            _gpu = _gpu with
            {
                CoreOffsetMhz = nextCore,
                MemoryOffsetMhz = nextMem,
                MaxClockMhz = nextMaxClk
            };
            _lastError = null;
        }

        return new TuningActionResult(true, "GPU 调校参数已应用", GetState());
    }

    public async Task<TuningActionResult> DisableGpuPowerLimitAsync(GpuPowerUnlockRequest req)
    {
        if (!req.ConfirmDangerous)
        {
            return Reject("必须明确确认高危操作后才能执行显卡功耗墙解除。");
        }

        if (!_options.MockMode)
        {
            var ecExe = ResolveEcAccessToolPath();
            if (ecExe is null)
            {
                return Fail("未找到 EC-Access-Tool.exe，无法写入 EC 0xE4 寄存器。");
            }

            var step1 = RunProcess(ecExe, "-winring0 -w 0xE4 00", 5000);
            if (!step1.Ok)
            {
                return Fail($"EC 写入 0xE4=00 失败: {step1.Output}");
            }

            await Task.Delay(2000);

            var step2 = RunProcess(ecExe, "-winring0 -w 0xE4 05", 5000);
            if (!step2.Ok)
            {
                return Fail($"EC 写入 0xE4=05 失败: {step2.Output}");
            }
        }

        lock (_lock)
        {
            _gpu = _gpu with { PowerLimitDisabled = true };
            _lastError = null;
        }

        return new TuningActionResult(true, "显卡功耗墙解除序列已写入 EC (0xE4)，请密切关注 GPU 温度。", GetState());
    }

    public TuningActionResult ResetDefaults()
    {
        var errors = new List<string>();

        if (!_options.MockMode)
        {
            if (_nvApiAvailable && !TrySetNvClocks(0, 0, out var nvErr))
            {
                errors.Add(nvErr!);
            }

            var smiRes = RunProcess("nvidia-smi", "-rgc", 5000);
            if (!smiRes.Ok && _nvApiAvailable)
            {
                errors.Add($"解除 GPU 锁频失败: {smiRes.Output}");
            }

            TrySetPowerCfgTurbo(true, out _);
            TrySetPowerCfgMaxClock(0, out _);
            TrySetPowerOverlay("balanced", out _);

            if (_cpu.CurveOptimizerAllCore != 0)
            {
                TryApplySmuSetting("set-coall", 0x100000u, errors);
            }
        }

        _fanCurve.SetEnabled(false);
        _control.SetMaxFan(false);
        _control.SetPerformanceMode("balance");

        lock (_lock)
        {
            _cpu = new CpuTuningState();
            _gpu = new GpuTuningState();
            _lastError = errors.Count > 0 ? string.Join("；", errors) : null;
        }

        return new TuningActionResult(
            errors.Count == 0,
            errors.Count == 0 ? "已恢复所有 CPU/GPU/风扇参数至安全默认状态" : $"部分还原出现提示: {string.Join("；", errors)}",
            GetState());
    }

    private bool TrySetNvClocks(int coreOffsetMhz, int memOffsetMhz, out string? error)
    {
        try
        {
            var gpus = PhysicalGPU.GetPhysicalGPUs();
            if (gpus is null || gpus.Length == 0)
            {
                _nvApiAvailable = false;
                error = "未检测到可用的 NVIDIA GPU。";
                return false;
            }

            var gpu = gpus[0];
            var coreEntry = new PerformanceStates20ClockEntryV1(
                PublicClockDomain.Graphics,
                new PerformanceStates20ParameterDelta(coreOffsetMhz * 1000));
            var memEntry = new PerformanceStates20ClockEntryV1(
                PublicClockDomain.Memory,
                new PerformanceStates20ParameterDelta(memOffsetMhz * 1000));

            var pstateInfo = new PerformanceStates20InfoV1(
                new[]
                {
                    new PerformanceStates20InfoV1.PerformanceState20(
                        PerformanceStateId.P0_3DPerformance,
                        new[] { coreEntry, memEntry },
                        Array.Empty<PerformanceStates20BaseVoltageEntryV1>())
                },
                2u,
                0u);

            GPUApi.SetPerformanceStates20(gpu.Handle, pstateInfo);
            _nvApiAvailable = true;
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = $"NvAPI 设置超频失败: {ex.Message}";
            return false;
        }
    }

    private bool TryApplySmuSetting(string commandName, uint value, List<string> warnings)
    {
        EnsureSmuInitialized();
        if (_smuApplyMethod is null)
        {
            warnings.Add("Ryzen SMU 接口未就绪（需以管理员运行且在支持的 AMD 平台下使用）");
            return false;
        }

        try
        {
            _smuApplyMethod.Invoke(null, new object[] { commandName, value });
            return true;
        }
        catch (Exception ex)
        {
            var msg = ex.InnerException?.Message ?? ex.Message;
            warnings.Add($"SMU {commandName} 执行失败: {msg}");
            return false;
        }
    }

    private void EnsureSmuInitialized()
    {
        if (_smuInitializedAttempted) return;
        _smuInitializedAttempted = true;

        try
        {
            var asmPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "第三方蛟龙游戏控制中心.dll"));
            if (!File.Exists(asmPath))
            {
                asmPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "第三方蛟龙游戏控制中心.dll"));
            }

            if (!File.Exists(asmPath))
            {
                _smuAvailable = false;
                return;
            }

            var asm = Assembly.LoadFrom(asmPath);
            var familyType = asm.GetType("Universal_x86_Tuning_Utility.Scripts.Family");
            var setCpuFamily = familyType?.GetMethod("setCpuFamily", BindingFlags.Public | BindingFlags.Static);
            setCpuFamily?.Invoke(null, null);

            var smuCmdType = asm.GetType("RyzenSmu.SMUCommands");
            _smuApplyMethod = smuCmdType?.GetMethod("applySettings", BindingFlags.Public | BindingFlags.Static);
            _smuAvailable = _smuApplyMethod is not null;
        }
        catch (Exception ex)
        {
            _smuAvailable = false;
            _logger.LogDebug(ex, "Ryzen SMU reflection initialization failed.");
        }
    }

    private static bool TryGetActiveScheme(out Guid schemeGuid, out string? error)
    {
        nint ptr = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, ref ptr) != 0 || ptr == IntPtr.Zero)
            {
                schemeGuid = Guid.Empty;
                error = "无法获取当前 Windows 电源计划。";
                return false;
            }
            schemeGuid = Marshal.PtrToStructure<Guid>(ptr);
            error = null;
            return true;
        }
        finally
        {
            if (ptr != IntPtr.Zero) LocalFree(ptr);
        }
    }

    private static bool TrySetPowerCfgTurbo(bool enabled, out string? error)
    {
        if (!TryGetActiveScheme(out var guid, out error)) return false;
        var val = enabled ? 2 : 0;
        var r1 = RunProcess("powercfg", $"/setacvalueindex {guid} 54533251-82be-4824-96c1-47b60b740d00 be337238-0d82-4146-a960-4f3749d470c7 {val}", 4000);
        var r2 = RunProcess("powercfg", $"/setdcvalueindex {guid} 54533251-82be-4824-96c1-47b60b740d00 be337238-0d82-4146-a960-4f3749d470c7 {val}", 4000);
        PowerSetActiveScheme(IntPtr.Zero, ref guid);
        if (!r1.Ok || !r2.Ok)
        {
            error = "设置电源计划睿频开关失败。";
            return false;
        }
        error = null;
        return true;
    }

    private static bool TrySetPowerCfgMaxClock(int mhz, out string? error)
    {
        if (!TryGetActiveScheme(out var guid, out error)) return false;
        var r1 = RunProcess("powercfg", $"/setacvalueindex {guid} 54533251-82be-4824-96c1-47b60b740d00 75b0ae3f-bce0-45a7-8c89-c9611c25e100 {mhz}", 4000);
        var r2 = RunProcess("powercfg", $"/setdcvalueindex {guid} 54533251-82be-4824-96c1-47b60b740d00 75b0ae3f-bce0-45a7-8c89-c9611c25e100 {mhz}", 4000);
        PowerSetActiveScheme(IntPtr.Zero, ref guid);
        if (!r1.Ok || !r2.Ok)
        {
            error = "设置 CPU 最大频率限制失败。";
            return false;
        }
        error = null;
        return true;
    }

    private static bool TrySetPowerOverlay(string overlay, out string? error)
    {
        var arg = overlay switch
        {
            "min" => "/overlaysetactive OVERLAY_SCHEME_MIN",
            "max" => "/overlaysetactive OVERLAY_SCHEME_MAX",
            _ => "/overlaysetactive overlay_scheme_none"
        };
        var res = RunProcess("powercfg", arg, 4000);
        if (!res.Ok)
        {
            error = $"切换电源能效覆盖失败: {res.Output}";
            return false;
        }
        error = null;
        return true;
    }

    private static string? ResolveEcAccessToolPath()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "EC-Access-Tool.exe");
        if (File.Exists(local)) return local;
        var parent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "EC-Access-Tool.exe"));
        return File.Exists(parent) ? parent : null;
    }

    private static (bool Ok, string Output) RunProcess(string fileName, string args, int timeoutMs)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo(fileName, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc is null) return (false, "无法启动进程");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                return (false, "进程执行超时");
            }
            var msg = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            return (proc.ExitCode == 0, msg);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private TuningActionResult Reject(string message) =>
        new(false, message, GetState());

    private TuningActionResult Fail(string message)
    {
        lock (_lock)
        {
            _lastError = message;
            return new TuningActionResult(false, message, BuildStateLocked());
        }
    }

    private TuningState BuildStateLocked() => new()
    {
        Cpu = _cpu,
        Gpu = _gpu,
        NvApiAvailable = _nvApiAvailable,
        SmuAvailable = _smuAvailable,
        LastError = _lastError
    };
}
