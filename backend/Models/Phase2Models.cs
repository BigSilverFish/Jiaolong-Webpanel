namespace JiaoLongWebPanel.Models;

public sealed record FanCurvePoint(int TempC, int Rpm);

public sealed record FanCurveConfig
{
    public bool Enabled { get; init; }
    public string SensorSource { get; init; } = "max"; // "max" | "cpu" | "gpu"
    public int HysteresisC { get; init; } = 2;
    public int EmergencyTempC { get; init; } = 95;
    public IReadOnlyList<FanCurvePoint> Points { get; init; } = new[]
    {
        new FanCurvePoint(40, 2200),
        new FanCurvePoint(50, 2500),
        new FanCurvePoint(60, 3000),
        new FanCurvePoint(70, 3600),
        new FanCurvePoint(78, 4300),
        new FanCurvePoint(85, 5100),
        new FanCurvePoint(92, 5800)
    };
}

public sealed record FanCurveRuntimeStatus
{
    public FanCurveConfig Config { get; init; } = new();
    public double ActiveTempC { get; init; }
    public int TargetRpm { get; init; }
    public bool WatchdogTriggered { get; init; }
    public long LastAppliedAtMs { get; init; }
    public string? LastError { get; init; }
}

public sealed record FanCurveActionResult(bool Success, string Message, FanCurveRuntimeStatus Status);

public sealed record CpuTuningState
{
    public int ShortPowerWatts { get; init; } = 65;
    public int LongPowerWatts { get; init; } = 55;
    public int TempWallC { get; init; } = 95;
    public int CurveOptimizerAllCore { get; init; } = 0; // -50..0
    public bool TurboBoostEnabled { get; init; } = true;
    public int MaxCpuClockMhz { get; init; } = 0; // 0 = unlimited, or 1500..5400
    public string PowerOverlay { get; init; } = "balanced"; // "min" | "balanced" | "max"
}

public sealed record GpuTuningState
{
    public int CoreOffsetMhz { get; init; } = 0; // 0..250
    public int MemoryOffsetMhz { get; init; } = 0; // 0..1000
    public int MaxClockMhz { get; init; } = 0; // 0 = unlocked, or 400..4000
    public bool PowerLimitDisabled { get; init; }
}

public sealed record TuningState
{
    public CpuTuningState Cpu { get; init; } = new();
    public GpuTuningState Gpu { get; init; } = new();
    public bool NvApiAvailable { get; init; }
    public bool SmuAvailable { get; init; }
    public string? LastError { get; init; }
}

public sealed record CpuTuningRequest(
    int? ShortPowerWatts,
    int? LongPowerWatts,
    int? TempWallC,
    int? CurveOptimizerAllCore,
    bool? TurboBoostEnabled,
    int? MaxCpuClockMhz,
    string? PowerOverlay);

public sealed record GpuTuningRequest(
    int? CoreOffsetMhz,
    int? MemoryOffsetMhz,
    int? MaxClockMhz);

public sealed record GpuPowerUnlockRequest(bool ConfirmDangerous);

public sealed record TuningActionResult(bool Success, string Message, TuningState State);

public sealed record SceneProfile
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool BuiltIn { get; init; }
    public string PerformanceMode { get; init; } = "balance";
    public bool MaxFan { get; init; }
    public bool LogoLight { get; init; } = true;
    public FanCurveConfig FanCurve { get; init; } = new();
    public CpuTuningState Cpu { get; init; } = new();
    public GpuTuningState Gpu { get; init; } = new();
}

public sealed record CreateProfileRequest(string Name, string? Description);

public sealed record ProfileApplyResult(
    bool Success,
    string Message,
    SceneProfile Profile,
    DeviceControlState DeviceState,
    FanCurveRuntimeStatus FanCurveStatus,
    TuningState TuningState);
