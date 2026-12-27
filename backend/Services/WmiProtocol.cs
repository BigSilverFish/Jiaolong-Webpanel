using System.Management;

namespace JiaoLongWebPanel.Services;

public enum WmiMethodName : byte
{
    SystemPerMode = 8,
    GPUMode = 9,
    RGBKeyboardStatus = 10,
    FnLock = 11,
    TPLock = 12,
    CPUGPUFanSpeed = 13,
    GPUFanSpeedNotUse = 14,
    Ambientlight = 15,
    RGBKeyboardMode = 16,
    RGBKeyboardColor = 17,
    RGBKeyboardBrightness = 18,
    SystemAcType = 19,
    MaxFanSpeedSwitch = 20,
    MaxFanSpeed = 21,
    CPUThermometer = 22,
    CPUPower = 23,
    Unknown = 255
}

public enum WmiMethodType : byte
{
    Get = 250,
    Set = 251
}

public enum WmiSystemPerMode : byte
{
    BalanceMode = 0,
    PerformanceMode = 1,
    QuietMode = 2,
    Unknown = byte.MaxValue
}

public enum WmiGpuMode : byte
{
    HybridMode = 0,
    DiscreteMode = 1,
    Unknown = byte.MaxValue
}

public enum WmiResultState : byte
{
    Off = 0,
    On = 1,
    Unknown = byte.MaxValue
}

public enum WmiRgbKeyboardMode : byte
{
    ModeOff = 0,
    ModeRgbAutoCyclic = 1,
    ModeRgbFixedMode = 2,
    ModeCustomColors = 3,
    Unknown = byte.MaxValue
}

public enum WmiSystemAcType : byte
{
    TypeC = 1,
    CircularHole = 2,
    Unknown = byte.MaxValue
}

public sealed record WmiCallResult(bool Success, byte[]? Data, string? Error = null);

public sealed class WmiProtocol
{
    private const string WmiNamespace = @"root\WMI";
    private const string WmiPath = "MICommonInterface.InstanceName='ACPI\\PNP0C14\\MIFS_0'";
    private readonly object _sync = new();
    private readonly ILogger<WmiProtocol> _logger;

    public bool WmiAvailable { get; private set; }
    public string? LastError { get; private set; }

    public WmiProtocol(ILogger<WmiProtocol> logger)
    {
        _logger = logger;
    }

    private static byte[] MakeMethodParams(WmiMethodType methodType, WmiMethodName methodName)
    {
        var buffer = new byte[32];
        buffer[1] = (byte)methodType;
        buffer[3] = (byte)methodName;
        return buffer;
    }

    public WmiCallResult Execute(byte[] inData)
    {
        if (inData.Length != 32)
        {
            return new WmiCallResult(false, null, "WMI payload must be 32 bytes.");
        }

        lock (_sync)
        {
            try
            {
                using var mo = new ManagementObject(WmiNamespace, WmiPath, null);
                using var inParams = mo.GetMethodParameters("MiInterface");
                inParams["InData"] = inData;
                using var outParams = mo.InvokeMethod("MiInterface", inParams, null);
                var outData = outParams?["OutData"] as byte[];
                if (outData is null || outData.Length < 8)
                {
                    WmiAvailable = false;
                    LastError = "WMI returned empty OutData.";
                    return new WmiCallResult(false, null, LastError);
                }

                WmiAvailable = true;
                LastError = null;
                return new WmiCallResult(true, outData);
            }
            catch (ManagementException ex)
            {
                WmiAvailable = false;
                LastError = $"WMI ManagementException ({ex.ErrorCode}): {ex.Message}";
                _logger.LogDebug(ex, "WMI call failed.");
                return new WmiCallResult(false, null, LastError);
            }
            catch (UnauthorizedAccessException ex)
            {
                WmiAvailable = false;
                LastError = $"WMI access denied (run as Administrator): {ex.Message}";
                _logger.LogDebug(ex, "WMI access denied.");
                return new WmiCallResult(false, null, LastError);
            }
            catch (Exception ex)
            {
                WmiAvailable = false;
                LastError = $"WMI error: {ex.Message}";
                _logger.LogDebug(ex, "Unexpected WMI error.");
                return new WmiCallResult(false, null, LastError);
            }
        }
    }

    public (bool Success, byte Value, string? Error) GetByte(WmiMethodName methodName)
    {
        var res = Execute(MakeMethodParams(WmiMethodType.Get, methodName));
        if (!res.Success || res.Data is null)
        {
            return (false, byte.MaxValue, res.Error);
        }

        return (true, res.Data[4], null);
    }

    public (bool Success, int CpuRpm, int GpuRpm, string? Error) GetFanSpeeds()
    {
        var res = Execute(MakeMethodParams(WmiMethodType.Get, WmiMethodName.CPUGPUFanSpeed));
        if (!res.Success || res.Data is null)
        {
            return (false, -1, -1, res.Error);
        }

        int cpuRpm = (res.Data[5] << 8) + res.Data[4];
        int gpuRpm = (res.Data[7] << 8) + res.Data[6];
        return (true, cpuRpm, gpuRpm, null);
    }

    public (bool Success, byte R, byte G, byte B, string? Error) GetRgbColor()
    {
        var res = Execute(MakeMethodParams(WmiMethodType.Get, WmiMethodName.RGBKeyboardColor));
        if (!res.Success || res.Data is null)
        {
            return (false, 0, 0, 0, res.Error);
        }

        return (true, res.Data[4], res.Data[5], res.Data[6], null);
    }

    public (bool Success, string? Error) SetByte(WmiMethodName methodName, byte value)
    {
        var payload = MakeMethodParams(WmiMethodType.Set, methodName);
        payload[4] = value;
        var res = Execute(payload);
        return (res.Success, res.Error);
    }

    public (bool Success, string? Error) SetBytes(WmiMethodName methodName, ReadOnlySpan<byte> values)
    {
        var payload = MakeMethodParams(WmiMethodType.Set, methodName);
        int len = Math.Min(values.Length, 28);
        values[..len].CopyTo(payload.AsSpan(4));
        var res = Execute(payload);
        return (res.Success, res.Error);
    }

    public (bool Success, string? Error) SetRgbKeyboardColor(byte r, byte g, byte b)
    {
        var modeRes = SetByte(WmiMethodName.RGBKeyboardMode, (byte)WmiRgbKeyboardMode.ModeRgbFixedMode);
        if (!modeRes.Success)
        {
            return modeRes;
        }

        return SetBytes(WmiMethodName.RGBKeyboardColor, new[] { r, g, b });
    }
}
