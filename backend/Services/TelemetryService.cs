using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using JiaoLongWebPanel.Models;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Options;
using NvAPIWrapper.GPU;

namespace JiaoLongWebPanel.Services;

public sealed class TelemetryService : IDisposable
{
    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var subHardware in hardware.SubHardware)
            {
                subHardware.Accept(this);
            }
        }

        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    private readonly PanelOptions _options;
    private readonly WmiProtocol _wmi;
    private readonly ILogger<TelemetryService> _logger;
    private readonly UpdateVisitor _visitor = new();
    private readonly object _lhmLock = new();
    private readonly object _powerProcLock = new();
    private readonly CancellationTokenSource _powerCts = new();
    private Computer? _computer;
    private bool _lhmInitialized;
    private Process? _nvidiaSmiProcess;
    private double _latestGpuPowerWatts;
    private long _lastGpuPowerUtcTicks;
    private int _mockTick;

    public bool IsAdministrator { get; }
    public TelemetrySnapshot LatestSnapshot { get; private set; } = new();

    public TelemetryService(
        IOptions<PanelOptions> options,
        WmiProtocol wmi,
        ILogger<TelemetryService> logger)
    {
        _options = options.Value;
        _wmi = wmi;
        _logger = logger;
        IsAdministrator = CheckIsAdministrator();

        if (!_options.MockMode)
        {
            TryInitHardwareMonitor();
            StartNvidiaSmiPowerReader();
        }
    }

    private static bool CheckIsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void TryInitHardwareMonitor()
    {
        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                // Disabled to avoid native AccessViolationException (0xC0000005) in LHM's NVML NvmlDeviceGetPowerUsage
                IsGpuEnabled = false,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = false,
                IsControllerEnabled = false,
                IsNetworkEnabled = false,
                IsStorageEnabled = false
            };
            _computer.Open();
            _lhmInitialized = true;
            _logger.LogInformation("LibreHardwareMonitor initialized (Admin={IsAdmin}).", IsAdministrator);
        }
        catch (Exception ex)
        {
            _lhmInitialized = false;
            _logger.LogWarning(ex, "LibreHardwareMonitor initialization failed; falling back to OS/WMI metrics.");
        }
    }

    public TelemetrySnapshot Sample(DeviceControlState controlState)
    {
        if (_options.MockMode)
        {
            var mock = BuildMockSnapshot(controlState);
            LatestSnapshot = mock;
            return mock;
        }

        var snapshot = SampleRealHardware(controlState);
        LatestSnapshot = snapshot;
        return snapshot;
    }

    private TelemetrySnapshot SampleRealHardware(DeviceControlState controlState)
    {
        string cpuName = "Processor";
        double cpuTemp = 0;
        double cpuLoad = 0;
        double cpuPower = 0;
        var cpuClocks = new List<double>();

        string gpuName = "Graphics Adapter";
        double gpuTemp = 0;
        double gpuLoad = 0;
        double gpuClock = 0;
        double gpuMemUsed = 0;
        double gpuMemTotal = 0;
        double gpuPower = 0;
        int lhmFanRpm = 0;

        double memUsedGb = 0;
        double memTotalGb = 0;
        double memPercent = 0;

        if (_lhmInitialized && _computer is not null)
        {
            lock (_lhmLock)
            {
                try
                {
                    _computer.Accept(_visitor);
                    foreach (var hw in _computer.Hardware)
                    {
                        if (hw.HardwareType == HardwareType.Cpu)
                        {
                            cpuName = hw.Name;
                            foreach (var s in hw.Sensors)
                            {
                                if (!s.Value.HasValue) continue;
                                double v = s.Value.Value;

                                if (s.SensorType == SensorType.Temperature)
                                {
                                    if (s.Name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ||
                                        s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                                        cpuTemp <= 0)
                                    {
                                        cpuTemp = v;
                                    }
                                }
                                else if (s.SensorType == SensorType.Load &&
                                         s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                                {
                                    cpuLoad = v;
                                }
                                else if (s.SensorType == SensorType.Power &&
                                         s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                                {
                                    cpuPower = v;
                                }
                                else if (s.SensorType == SensorType.Clock &&
                                         s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                                {
                                    cpuClocks.Add(v);
                                }
                            }
                        }
                        else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                        {
                            bool preferThisGpu = hw.HardwareType == HardwareType.GpuNvidia || gpuName == "Graphics Adapter";
                            if (!preferThisGpu) continue;

                            gpuName = hw.Name;
                            foreach (var s in hw.Sensors)
                            {
                                if (!s.Value.HasValue) continue;
                                double v = s.Value.Value;

                                if (s.SensorType == SensorType.Temperature &&
                                    s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                                {
                                    gpuTemp = v;
                                }
                                else if (s.SensorType == SensorType.Load &&
                                         s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                                {
                                    gpuLoad = v;
                                }
                                else if (s.SensorType == SensorType.Clock &&
                                         s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                                {
                                    gpuClock = v;
                                }
                                else if (s.SensorType == SensorType.Power)
                                {
                                    gpuPower = v;
                                }
                                else if (s.SensorType == SensorType.SmallData)
                                {
                                    if (s.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase))
                                        gpuMemUsed = v;
                                    else if (s.Name.Contains("Memory Total", StringComparison.OrdinalIgnoreCase))
                                        gpuMemTotal = v;
                                }
                                else if (s.SensorType == SensorType.Fan && lhmFanRpm <= 0)
                                {
                                    lhmFanRpm = (int)Math.Round(v);
                                }
                            }
                        }
                        else if (hw.HardwareType == HardwareType.Memory)
                        {
                            double used = 0;
                            double avail = 0;
                            foreach (var s in hw.Sensors)
                            {
                                if (!s.Value.HasValue) continue;
                                if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase))
                                    used = s.Value.Value;
                                else if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Available", StringComparison.OrdinalIgnoreCase))
                                    avail = s.Value.Value;
                                else if (s.SensorType == SensorType.Load && s.Name.Equals("Memory", StringComparison.OrdinalIgnoreCase))
                                    memPercent = s.Value.Value;
                            }
                            if (used + avail > 0)
                            {
                                memUsedGb = used;
                                memTotalGb = used + avail;
                                if (memPercent <= 0)
                                    memPercent = memUsedGb / memTotalGb * 100.0;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error traversing LibreHardwareMonitor.");
                }
            }
        }

        if (memTotalGb <= 0)
        {
            (memUsedGb, memTotalGb, memPercent) = ReadOsMemory();
        }

        try
        {
            var gpus = PhysicalGPU.GetPhysicalGPUs();
            if (gpus is { Length: > 0 })
            {
                var nvGpu = gpus[0];
                gpuName = nvGpu.FullName;
                var sensor = nvGpu.ThermalInformation?.ThermalSensors?.FirstOrDefault();
                if (sensor is not null)
                {
                    gpuTemp = sensor.CurrentTemperature;
                }
                gpuLoad = nvGpu.UsageInformation?.GPU?.Percentage ?? 0;
                gpuClock = (nvGpu.CurrentClockFrequencies?.GraphicsClock.Frequency ?? 0) / 1000.0;
                var memInfo = nvGpu.MemoryInformation;
                if (memInfo is not null && memInfo.DedicatedVideoMemoryInkB > 0)
                {
                    double totalMb = memInfo.DedicatedVideoMemoryInkB / 1024.0;
                    double availMb = memInfo.CurrentAvailableDedicatedVideoMemoryInkB / 1024.0;
                    gpuMemTotal = totalMb;
                    gpuMemUsed = Math.Max(0, totalMb - availMb);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "NvAPIWrapper GPU telemetry read skipped (dGPU may be asleep).");
        }

        long ageTicks = DateTime.UtcNow.Ticks - Volatile.Read(ref _lastGpuPowerUtcTicks);
        if (ageTicks >= 0 && ageTicks <= TimeSpan.FromSeconds(5).Ticks)
        {
            gpuPower = Volatile.Read(ref _latestGpuPowerWatts);
        }

        var (diskUsedGb, diskTotalGb, diskPercent) = ReadLocalDisks();

        var fanWmi = _wmi.GetFanSpeeds();
        int cpuRpm = fanWmi.Success && fanWmi.CpuRpm >= 0 ? fanWmi.CpuRpm : lhmFanRpm;
        int gpuRpm = fanWmi.Success && fanWmi.GpuRpm >= 0 ? fanWmi.GpuRpm : lhmFanRpm;
        string fanSource = fanWmi.Success ? "wmi" : (lhmFanRpm > 0 ? "lhm" : "unavailable");

        return new TelemetrySnapshot
        {
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsMock = false,
            Cpu = new CpuMetrics
            {
                Name = cpuName,
                TemperatureC = SafeDouble(cpuTemp, 1),
                UsagePercent = SafeDouble(cpuLoad, 1),
                PowerWatts = SafeDouble(cpuPower, 1),
                ClockMhz = cpuClocks.Count > 0 ? SafeDouble(cpuClocks.Where(double.IsFinite).DefaultIfEmpty(0).Average(), 0) : 0
            },
            Gpu = new GpuMetrics
            {
                Name = gpuName,
                TemperatureC = SafeDouble(gpuTemp, 1),
                UsagePercent = SafeDouble(gpuLoad, 1),
                ClockMhz = SafeDouble(gpuClock, 0),
                MemoryUsedMb = SafeDouble(gpuMemUsed, 0),
                MemoryTotalMb = SafeDouble(gpuMemTotal, 0),
                PowerWatts = SafeDouble(gpuPower, 1)
            },
            Fans = new FanMetrics
            {
                CpuRpm = cpuRpm,
                GpuRpm = gpuRpm,
                Source = fanSource
            },
            Memory = new MemoryMetrics
            {
                UsedGb = SafeDouble(memUsedGb, 2),
                TotalGb = SafeDouble(memTotalGb, 2),
                UsagePercent = SafeDouble(memPercent, 1)
            },
            Disk = new DiskMetrics
            {
                UsedGb = SafeDouble(diskUsedGb, 1),
                TotalGb = SafeDouble(diskTotalGb, 1),
                UsagePercent = SafeDouble(diskPercent, 1)
            },
            Power = new PowerMetrics
            {
                AcType = controlState.AcType,
                OnAc = true
            }
        };
    }

    private static double SafeDouble(double value, int digits) =>
        double.IsFinite(value) ? Math.Round(value, digits) : 0.0;

    private TelemetrySnapshot BuildMockSnapshot(DeviceControlState controlState)
    {
        _mockTick++;
        double waveA = Math.Sin(_mockTick * 0.25);
        double waveB = Math.Cos(_mockTick * 0.19);

        double modeBoost = controlState.PerformanceMode switch
        {
            "performance" => 12,
            "quiet" => -10,
            _ => 0
        };

        double cpuLoad = Math.Clamp(34 + modeBoost * 0.8 + waveA * 14, 5, 98);
        double cpuTemp = Math.Clamp(62 + modeBoost * 0.7 + waveA * 4.5 - (controlState.MaxFan ? 9 : 0), 38, 95);
        double gpuLoad = Math.Clamp(42 + modeBoost + waveB * 18, 2, 99);
        double gpuTemp = Math.Clamp(58 + modeBoost * 0.6 + waveB * 3.8 - (controlState.MaxFan ? 8 : 0), 35, 88);

        int baseFan = controlState.PerformanceMode switch
        {
            "performance" => 3600,
            "quiet" => 2100,
            _ => 2700
        };
        int cpuRpm = controlState.MaxFan ? 5450 + (int)(waveA * 45) : baseFan + (int)(cpuTemp * 12 + waveA * 80);
        int gpuRpm = controlState.MaxFan ? 5600 + (int)(waveB * 55) : baseFan + 150 + (int)(gpuTemp * 10 + waveB * 90);

        return new TelemetrySnapshot
        {
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            IsMock = true,
            Cpu = new CpuMetrics
            {
                Name = "AMD Ryzen 7 7840H (Mock)",
                TemperatureC = Math.Round(cpuTemp, 1),
                UsagePercent = Math.Round(cpuLoad, 1),
                PowerWatts = Math.Round(38 + modeBoost * 1.4 + waveA * 8, 1),
                ClockMhz = Math.Round(4150 + modeBoost * 45 + waveA * 180, 0)
            },
            Gpu = new GpuMetrics
            {
                Name = "NVIDIA GeForce RTX 4060 Laptop (Mock)",
                TemperatureC = Math.Round(gpuTemp, 1),
                UsagePercent = Math.Round(gpuLoad, 1),
                ClockMhz = Math.Round(1980 + modeBoost * 25 + waveB * 140, 0),
                MemoryUsedMb = Math.Round(3120 + waveB * 160, 0),
                MemoryTotalMb = 8192,
                PowerWatts = Math.Round(68 + modeBoost * 2.1 + waveB * 14, 1)
            },
            Fans = new FanMetrics
            {
                CpuRpm = Math.Max(0, cpuRpm),
                GpuRpm = Math.Max(0, gpuRpm),
                Source = "mock"
            },
            Memory = new MemoryMetrics
            {
                UsedGb = Math.Round(14.6 + waveA * 0.4, 2),
                TotalGb = 32.0,
                UsagePercent = Math.Round((14.6 + waveA * 0.4) / 32.0 * 100.0, 1)
            },
            Disk = new DiskMetrics
            {
                UsedGb = 468.2,
                TotalGb = 953.8,
                UsagePercent = 49.1
            },
            Power = new PowerMetrics
            {
                AcType = controlState.AcType == "unknown" ? "dc" : controlState.AcType,
                OnAc = true
            }
        };
    }

    private static (double UsedGb, double TotalGb, double Percent) ReadOsMemory()
    {
        try
        {
            var mem = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
            {
                double totalGb = mem.ullTotalPhys / 1073741824.0;
                double availGb = mem.ullAvailPhys / 1073741824.0;
                double usedGb = totalGb - availGb;
                return (usedGb, totalGb, usedGb / totalGb * 100.0);
            }
        }
        catch
        {
            // Ignore OS memory query failure.
        }

        return (0, 0, 0);
    }

    private static (double UsedGb, double TotalGb, double Percent) ReadLocalDisks()
    {
        try
        {
            long totalBytes = 0;
            long freeBytes = 0;
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.IsReady && drive.DriveType == DriveType.Fixed)
                {
                    totalBytes += drive.TotalSize;
                    freeBytes += drive.TotalFreeSpace;
                }
            }

            if (totalBytes > 0)
            {
                double totalGb = totalBytes / 1073741824.0;
                double usedGb = (totalBytes - freeBytes) / 1073741824.0;
                return (usedGb, totalGb, usedGb / totalGb * 100.0);
            }
        }
        catch
        {
            // Ignore drive enumeration failure.
        }

        return (0, 0, 0);
    }

    private void StartNvidiaSmiPowerReader()
    {
        var thread = new Thread(RunNvidiaSmiPowerLoop)
        {
            IsBackground = true,
            Name = "NvidiaSmiPowerReader"
        };
        thread.Start();
    }

    private void RunNvidiaSmiPowerLoop()
    {
        var token = _powerCts.Token;
        while (!token.IsCancellationRequested)
        {
            Process? proc = null;
            try
            {
                var exe = ResolveNvidiaSmiPath();
                proc = new Process
                {
                    StartInfo = new ProcessStartInfo(exe, "--query-gpu=power.draw --format=csv,noheader,nounits -l 1")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };

                if (!proc.Start())
                {
                    Thread.Sleep(10_000);
                    continue;
                }

                lock (_powerProcLock)
                {
                    _nvidiaSmiProcess = proc;
                }

                while (!token.IsCancellationRequested)
                {
                    var line = proc.StandardOutput.ReadLine();
                    if (line is null) break;

                    if (double.TryParse(line.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var watts) &&
                        double.IsFinite(watts) && watts >= 0)
                    {
                        Volatile.Write(ref _latestGpuPowerWatts, watts);
                        Volatile.Write(ref _lastGpuPowerUtcTicks, DateTime.UtcNow.Ticks);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "nvidia-smi power reader exited; retrying later.");
            }
            finally
            {
                lock (_powerProcLock)
                {
                    if (ReferenceEquals(_nvidiaSmiProcess, proc))
                    {
                        _nvidiaSmiProcess = null;
                    }
                }

                if (proc is not null)
                {
                    try
                    {
                        if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                        // Ignore cleanup error.
                    }
                    proc.Dispose();
                }
            }

            if (!token.IsCancellationRequested)
            {
                if (token.WaitHandle.WaitOne(10_000)) break;
            }
        }
    }

    private static string ResolveNvidiaSmiPath()
    {
        var sys32 = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (File.Exists(sys32)) return sys32;

        var nvsmi = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
        if (File.Exists(nvsmi)) return nvsmi;

        return "nvidia-smi";
    }

    public void Dispose()
    {
        _powerCts.Cancel();
        lock (_powerProcLock)
        {
            try
            {
                if (_nvidiaSmiProcess is { HasExited: false })
                {
                    _nvidiaSmiProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore kill error.
            }
        }

        lock (_lhmLock)
        {
            try
            {
                _computer?.Close();
            }
            catch
            {
                // Ignore cleanup error.
            }
        }
        _powerCts.Dispose();
    }
}
