using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using JiaoLongWebPanel.Models;
using Microsoft.Extensions.Options;
using Microsoft.Win32;

namespace JiaoLongWebPanel.Services;

public sealed class TrayIconService : IHostedService, IDisposable
{
    private sealed class TaskbarWatcherWindow : NativeWindow, IDisposable
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessage(string lpString);

        private readonly uint _taskbarCreatedMsg;
        private readonly Action _onTaskbarCreated;

        public TaskbarWatcherWindow(Action onTaskbarCreated)
        {
            _onTaskbarCreated = onTaskbarCreated;
            _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (_taskbarCreatedMsg != 0 && (uint)m.Msg == _taskbarCreatedMsg)
            {
                _onTaskbarCreated();
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }

    private readonly PanelOptions _options;
    private readonly TelemetryService _telemetry;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<TrayIconService> _logger;

    private Thread? _uiThread;
    private NotifyIcon? _notifyIcon;
    private System.Windows.Forms.Timer? _tooltipTimer;
    private ApplicationContext? _appContext;
    private TaskbarWatcherWindow? _taskbarWatcher;
    private Icon? _loadedIcon;
    private readonly ManualResetEventSlim _readyEvent = new(false);

    public TrayIconService(
        IOptions<PanelOptions> options,
        TelemetryService telemetry,
        IHostApplicationLifetime lifetime,
        ILogger<TrayIconService> logger)
    {
        _options = options.Value;
        _telemetry = telemetry;
        _lifetime = lifetime;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _uiThread = new Thread(RunTrayLoop)
        {
            IsBackground = true,
            Name = "JiaoLongTrayThread"
        };
        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.Start();
        _readyEvent.Wait(TimeSpan.FromSeconds(3));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        ShutdownTray();
        return Task.CompletedTask;
    }

    private void RunTrayLoop()
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) =>
            {
                ServiceLog.Error("WinForms thread exception", e.Exception);
                _logger.LogWarning(e.Exception, "WinForms UI thread exception.");
            };

            var iconPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (!File.Exists(iconPath))
            {
                iconPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "app.ico"));
            }

            if (File.Exists(iconPath))
            {
                _loadedIcon = new Icon(iconPath);
            }

            var menu = new ContextMenuStrip();
            menu.Items.Add("打开控制台网页", null, (_, _) => OpenLocalDashboard());
            menu.Items.Add("查看/复制局域网地址", null, (_, _) => ShowAndCopyLanUrls());
            menu.Items.Add("复制 ADB 有线直连命令", null, (_, _) => CopyAdbCommand());
            menu.Items.Add("查看运行日志", null, (_, _) => OpenServiceLog());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出服务", null, (_, _) =>
            {
                ServiceLog.Info("User requested shutdown from tray icon.");
                _lifetime.StopApplication();
            });

            _notifyIcon = new NotifyIcon
            {
                Icon = _loadedIcon ?? SystemIcons.Application,
                Text = TruncateTooltip($"蛟龙平板控制台 :{_options.Port}"),
                Visible = true,
                ContextMenuStrip = menu
            };

            _notifyIcon.DoubleClick += (_, _) => OpenLocalDashboard();

            _taskbarWatcher = new TaskbarWatcherWindow(() =>
            {
                if (_notifyIcon is not null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Visible = true;
                    ServiceLog.Info("Taskbar recreated (Explorer restart); restored tray icon.");
                }
            });

            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            _tooltipTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            _tooltipTimer.Tick += (_, _) => UpdateTooltip();
            _tooltipTimer.Start();

            var urls = GetLanUrls(_options.Port);
            var firstUrl = urls.FirstOrDefault() ?? $"http://127.0.0.1:{_options.Port}";
            var adminText = _telemetry.IsAdministrator ? "管理员" : "普通权限";
            var modeText = _options.MockMode ? "MOCK 模拟" : adminText;
            _notifyIcon.ShowBalloonTip(
                3500,
                "蛟龙平板控制中心已后台运行",
                $"模式: {modeText}\n平板访问: {firstUrl}\n默认 PIN: {_options.Pin}",
                ToolTipIcon.Info);

            _appContext = new ApplicationContext();
            _readyEvent.Set();
            Application.Run(_appContext);
        }
        catch (Exception ex)
        {
            ServiceLog.Error("Failed to start system tray icon", ex);
            _logger.LogWarning(ex, "Failed to start system tray icon.");
            _readyEvent.Set();
        }
        finally
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        ServiceLog.Info($"Power mode changed: {e.Mode}");
        if (e.Mode == PowerModes.Resume && _notifyIcon is not null)
        {
            _notifyIcon.Visible = true;
        }
    }

    private void UpdateTooltip()
    {
        if (_notifyIcon is null) return;
        var snap = _telemetry.LatestSnapshot;
        var text = $"蛟龙:{_options.Port} CPU {snap.Cpu.TemperatureC:0}° GPU {snap.Gpu.TemperatureC:0}° 风扇 {snap.Fans.CpuRpm}";
        _notifyIcon.Text = TruncateTooltip(text);
    }

    private static string TruncateTooltip(string raw) =>
        raw.Length <= 63 ? raw : raw[..63];

    private void OpenLocalDashboard()
    {
        try
        {
            Process.Start(new ProcessStartInfo($"http://127.0.0.1:{_options.Port}")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to open browser.");
        }
    }

    private void OpenServiceLog()
    {
        try
        {
            if (!File.Exists(ServiceLog.LogPath))
            {
                ServiceLog.Info("Log viewed from tray icon.");
            }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{ServiceLog.LogPath}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to open service log.");
        }
    }

    private void ShowAndCopyLanUrls()
    {
        var urls = GetLanUrls(_options.Port);
        var primary = urls.FirstOrDefault() ?? $"http://127.0.0.1:{_options.Port}";
        try
        {
            Clipboard.SetText(primary);
        }
        catch
        {
            // Ignore clipboard failure.
        }

        var listText = string.Join(Environment.NewLine, urls.Select(u => "  " + u));
        MessageBox.Show(
            $"已复制首选地址到剪贴板：\n{primary}\n\n全部可用局域网地址：\n{listText}\n\nUSB 有线命令：\n  adb reverse tcp:{_options.Port} tcp:{_options.Port}\n\n默认解锁 PIN：{_options.Pin}",
            "蛟龙平板控制中心 - 访问地址",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void CopyAdbCommand()
    {
        var cmd = $"adb reverse tcp:{_options.Port} tcp:{_options.Port}";
        try
        {
            Clipboard.SetText(cmd);
            _notifyIcon?.ShowBalloonTip(2000, "已复制 ADB 命令", cmd, ToolTipIcon.Info);
        }
        catch
        {
            // Ignore clipboard failure.
        }
    }

    private static IReadOnlyList<string> GetLanUrls(int port)
    {
        var urls = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ip.Address))
                    {
                        urls.Add($"http://{ip.Address}:{port}");
                    }
                }
            }
        }
        catch
        {
            // Ignore enumeration error.
        }

        if (urls.Count == 0)
        {
            urls.Add($"http://127.0.0.1:{port}");
        }
        return urls.Distinct().ToList();
    }

    private void ShutdownTray()
    {
        try
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            if (_appContext is not null)
            {
                _tooltipTimer?.Stop();
                _taskbarWatcher?.Dispose();
                _taskbarWatcher = null;
                if (_notifyIcon is not null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Dispose();
                    _notifyIcon = null;
                }
                _appContext.ExitThread();
                _appContext = null;
            }
        }
        catch
        {
            // Ignore shutdown errors.
        }
    }

    public void Dispose()
    {
        ShutdownTray();
        _tooltipTimer?.Dispose();
        _taskbarWatcher?.Dispose();
        _loadedIcon?.Dispose();
        _readyEvent.Dispose();
    }
}
