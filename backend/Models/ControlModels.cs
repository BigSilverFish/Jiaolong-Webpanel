namespace JiaoLongWebPanel.Models;

public sealed class PanelOptions
{
    public int Port { get; set; } = 5180;
    public string Pin { get; set; } = "1234";
    public bool MockMode { get; set; } = false;
    public bool DefaultWriteUnlocked { get; set; } = false;
    public int TelemetryIntervalMs { get; set; } = 1000;
}

public sealed record RgbColor(byte R, byte G, byte B);

public sealed record DeviceControlState
{
    public string PerformanceMode { get; init; } = "balance";
    public bool MaxFan { get; init; }
    public bool LogoLight { get; init; }
    public string KeyboardMode { get; init; } = "fixed";
    public int KeyboardBrightness { get; init; } = 2;
    public RgbColor KeyboardColor { get; init; } = new(0, 229, 255);
    public bool FnLock { get; init; }
    public bool TpLock { get; init; }
    public string GpuMode { get; init; } = "hybrid";
    public string AcType { get; init; } = "unknown";
    public bool PendingRebootForGpuMode { get; init; }
    public bool WmiAvailable { get; init; }
    public string? LastError { get; init; }
}

public sealed record PanelStatusResponse
{
    public string AppName { get; init; } = "蛟龙平板控制中心";
    public string Phase { get; init; } = "Phase 1";
    public int Port { get; init; }
    public bool IsAdministrator { get; init; }
    public bool WmiAvailable { get; init; }
    public bool MockMode { get; init; }
    public bool WriteUnlocked { get; init; }
    public int TelemetryIntervalMs { get; init; }
    public IReadOnlyList<string> LanUrls { get; init; } = Array.Empty<string>();
    public string AdbCommand { get; init; } = string.Empty;
}

public sealed record UnlockRequest(string Pin);
public sealed record UnlockResponse(bool Success, string? Token, bool WriteUnlocked, string Message);

public sealed record PerformanceModeRequest(string Mode);
public sealed record ToggleRequest(bool Enabled);
public sealed record KeyboardRequest(string? Mode, int? Brightness, RgbColor? Color);
public sealed record LocksRequest(bool? FnLock, bool? TpLock);
public sealed record GpuModeRequest(string Mode);

public sealed record ControlActionResult(bool Success, string Message, DeviceControlState State);

public sealed record TelemetryStreamPacket(
    string Type,
    TelemetrySnapshot Telemetry,
    DeviceControlState DeviceState,
    bool WriteUnlocked,
    FanCurveRuntimeStatus? FanCurveStatus = null,
    TuningState? TuningState = null);
