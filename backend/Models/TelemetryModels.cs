namespace JiaoLongWebPanel.Models;

public sealed record CpuMetrics
{
    public string Name { get; init; } = "AMD Ryzen Processor";
    public double TemperatureC { get; init; }
    public double UsagePercent { get; init; }
    public double PowerWatts { get; init; }
    public double ClockMhz { get; init; }
}

public sealed record GpuMetrics
{
    public string Name { get; init; } = "NVIDIA GeForce GPU";
    public double TemperatureC { get; init; }
    public double UsagePercent { get; init; }
    public double ClockMhz { get; init; }
    public double MemoryUsedMb { get; init; }
    public double MemoryTotalMb { get; init; }
    public double PowerWatts { get; init; }
}

public sealed record FanMetrics
{
    public int CpuRpm { get; init; }
    public int GpuRpm { get; init; }
    public string Source { get; init; } = "none";
}

public sealed record MemoryMetrics
{
    public double UsedGb { get; init; }
    public double TotalGb { get; init; }
    public double UsagePercent { get; init; }
}

public sealed record DiskMetrics
{
    public double UsedGb { get; init; }
    public double TotalGb { get; init; }
    public double UsagePercent { get; init; }
}

public sealed record PowerMetrics
{
    public string AcType { get; init; } = "unknown";
    public bool OnAc { get; init; } = true;
}

public sealed record TelemetrySnapshot
{
    public long TimestampMs { get; init; }
    public bool IsMock { get; init; }
    public CpuMetrics Cpu { get; init; } = new();
    public GpuMetrics Gpu { get; init; } = new();
    public FanMetrics Fans { get; init; } = new();
    public MemoryMetrics Memory { get; init; } = new();
    public DiskMetrics Disk { get; init; } = new();
    public PowerMetrics Power { get; init; } = new();
}
