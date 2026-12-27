using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using JiaoLongWebPanel.Models;
using JiaoLongWebPanel.Services;
using Microsoft.Extensions.Options;

var cliOverrides = new Dictionary<string, string?>();
var filteredArgs = new List<string>();
bool disableTray = false;
bool silentDup = false;

foreach (var arg in args)
{
    if (string.Equals(arg, "--mock", StringComparison.OrdinalIgnoreCase))
    {
        cliOverrides["Panel:MockMode"] = "true";
    }
    else if (string.Equals(arg, "--no-tray", StringComparison.OrdinalIgnoreCase))
    {
        disableTray = true;
    }
    else if (string.Equals(arg, "--silent-dup", StringComparison.OrdinalIgnoreCase))
    {
        silentDup = true;
    }
    else if (arg.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
    {
        cliOverrides["Panel:Port"] = arg["--port=".Length..];
    }
    else
    {
        filteredArgs.Add(arg);
    }
}

var contentRoot = Directory.GetCurrentDirectory();
if (!Directory.Exists(Path.Combine(contentRoot, "wwwroot")) &&
    Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")))
{
    contentRoot = AppContext.BaseDirectory;
}

ServiceLog.Initialize(contentRoot);
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    ServiceLog.Error($"Unhandled exception (IsTerminating={e.IsTerminating})", e.ExceptionObject as Exception);
TaskScheduler.UnobservedTaskException += (_, e) =>
{
    ServiceLog.Error("Unobserved task exception", e.Exception);
    e.SetObserved();
};

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = filteredArgs.ToArray(),
    ContentRootPath = contentRoot
});

if (cliOverrides.Count > 0)
{
    builder.Configuration.AddInMemoryCollection(cliOverrides);
}

builder.Services.Configure<PanelOptions>(builder.Configuration.GetSection("Panel"));
var panelOptions = builder.Configuration.GetSection("Panel").Get<PanelOptions>() ?? new PanelOptions();

using var singleInstanceMutex = new Mutex(true, $@"Local\JiaoLongWebPanel_{panelOptions.Port}", out bool createdNew);
if (!createdNew)
{
    if (!disableTray && !silentDup)
    {
        System.Windows.Forms.MessageBox.Show(
            $"蛟龙平板控制中心已在运行（端口 {panelOptions.Port}），请查看右下角系统托盘图标。",
            "提示",
            System.Windows.Forms.MessageBoxButtons.OK,
            System.Windows.Forms.MessageBoxIcon.Information);
    }
    return;
}

builder.WebHost.UseUrls($"http://0.0.0.0:{panelOptions.Port}");

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod());
});

builder.Services.AddSingleton<WmiProtocol>();
builder.Services.AddSingleton<PinAuthService>();
builder.Services.AddSingleton<TelemetryService>();
builder.Services.AddSingleton<HardwareControlService>();
builder.Services.AddSingleton<FanCurveService>();
builder.Services.AddSingleton<TuningService>();
builder.Services.AddSingleton<ProfileService>();
builder.Services.AddSingleton<TelemetryBroadcastService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FanCurveService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<TelemetryBroadcastService>());
if (!disableTray)
{
    builder.Services.AddHostedService<TrayIconService>();
}

var app = builder.Build();

app.UseCors();
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(20)
});

app.UseDefaultFiles();
app.UseStaticFiles();

static IReadOnlyList<string> GetLanUrls(int port)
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
        // Ignore network enumeration error.
    }

    if (urls.Count == 0)
    {
        urls.Add($"http://127.0.0.1:{port}");
    }

    return urls.Distinct().ToList();
}

app.MapGet("/api/status", (
    IOptions<PanelOptions> opts,
    TelemetryService telemetry,
    HardwareControlService control,
    PinAuthService auth) =>
{
    var cfg = opts.Value;
    var state = control.GetStateSnapshot();
    return Results.Ok(new PanelStatusResponse
    {
        Phase = "Phase 2",
        Port = cfg.Port,
        IsAdministrator = telemetry.IsAdministrator,
        WmiAvailable = state.WmiAvailable,
        MockMode = cfg.MockMode,
        WriteUnlocked = auth.WriteUnlocked,
        TelemetryIntervalMs = cfg.TelemetryIntervalMs,
        LanUrls = GetLanUrls(cfg.Port),
        AdbCommand = $"adb reverse tcp:{cfg.Port} tcp:{cfg.Port}"
    });
});

app.MapPost("/api/auth/unlock", (UnlockRequest req, PinAuthService auth) =>
{
    var res = auth.Unlock(req.Pin);
    return res.Success
        ? Results.Ok(res)
        : Results.Json(res, statusCode: StatusCodes.Status401Unauthorized);
});

app.MapPost("/api/auth/lock", (PinAuthService auth) =>
{
    auth.Lock();
    return Results.Ok(new { success = true, writeUnlocked = false, message = "已锁定写入控制" });
});

app.MapGet("/api/telemetry", (TelemetryService telemetry, HardwareControlService control) =>
    Results.Ok(telemetry.Sample(control.GetStateSnapshot())));

app.MapGet("/api/control/state", (HardwareControlService control) =>
    Results.Ok(control.RefreshFromHardware()));

app.MapPost("/api/control/performance-mode", (HttpContext ctx, PerformanceModeRequest req, PinAuthService auth, HardwareControlService control) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = control.SetPerformanceMode(req.Mode);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/control/max-fan", (HttpContext ctx, ToggleRequest req, PinAuthService auth, HardwareControlService control) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = control.SetMaxFan(req.Enabled);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/control/logo-light", (HttpContext ctx, ToggleRequest req, PinAuthService auth, HardwareControlService control) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = control.SetLogoLight(req.Enabled);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/control/keyboard", (HttpContext ctx, KeyboardRequest req, PinAuthService auth, HardwareControlService control) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = control.SetKeyboard(req);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/control/locks", (HttpContext ctx, LocksRequest req, PinAuthService auth, HardwareControlService control) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = control.SetLocks(req);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/control/gpu-mode", (HttpContext ctx, GpuModeRequest req, PinAuthService auth, HardwareControlService control) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = control.SetGpuMode(req.Mode);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

// Phase 2: Fan curve endpoints
app.MapGet("/api/fancurve", (FanCurveService fanCurve) =>
    Results.Ok(fanCurve.GetStatus()));

app.MapPost("/api/fancurve", (HttpContext ctx, FanCurveConfig req, PinAuthService auth, FanCurveService fanCurve) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = fanCurve.UpdateConfig(req);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/fancurve/import-appinfo", (HttpContext ctx, PinAuthService auth, FanCurveService fanCurve) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = fanCurve.ImportFromAppMachineInfo();
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

// Phase 2: CPU & GPU tuning endpoints
app.MapGet("/api/tuning", (TuningService tuning) =>
    Results.Ok(tuning.GetState()));

app.MapPost("/api/tuning/cpu", (HttpContext ctx, CpuTuningRequest req, PinAuthService auth, TuningService tuning) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = tuning.ApplyCpuTuning(req);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/tuning/gpu", (HttpContext ctx, GpuTuningRequest req, PinAuthService auth, TuningService tuning) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = tuning.ApplyGpuTuning(req);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/tuning/gpu-power-unlock", async (HttpContext ctx, GpuPowerUnlockRequest req, PinAuthService auth, TuningService tuning) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = await tuning.DisableGpuPowerLimitAsync(req);
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapPost("/api/tuning/reset-defaults", (HttpContext ctx, PinAuthService auth, TuningService tuning) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = tuning.ResetDefaults();
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

// Phase 2: Scene profiles endpoints
app.MapGet("/api/profiles", (ProfileService profiles) =>
    Results.Ok(profiles.ListProfiles()));

app.MapPost("/api/profiles", (HttpContext ctx, CreateProfileRequest req, PinAuthService auth, ProfileService profiles) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var (success, message, profile) = profiles.SaveCurrentAsProfile(req);
    return success ? Results.Ok(new { success, message, profile }) : Results.BadRequest(new { success, message });
});

app.MapPost("/api/profiles/{id}/apply", (string id, HttpContext ctx, PinAuthService auth, ProfileService profiles) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var result = profiles.ApplyProfile(id);
    if (result is null)
        return Results.NotFound(new { success = false, message = "未找到指定的场景预设。" });
    return result.Success ? Results.Ok(result) : Results.BadRequest(result);
});

app.MapDelete("/api/profiles/{id}", (string id, HttpContext ctx, PinAuthService auth, ProfileService profiles) =>
{
    if (!auth.AuthorizeWrite(ctx, out var reason))
        return Results.Json(new { success = false, message = reason }, statusCode: StatusCodes.Status401Unauthorized);
    var (success, message) = profiles.DeleteProfile(id);
    return success ? Results.Ok(new { success, message }) : Results.BadRequest(new { success, message });
});

app.Map("/ws/telemetry", async (HttpContext context, TelemetryBroadcastService broadcaster) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await broadcaster.HandleClientAsync(socket, context.RequestAborted);
});

app.MapFallbackToFile("index.html");

app.Lifetime.ApplicationStarted.Register(() =>
{
    var telemetry = app.Services.GetRequiredService<TelemetryService>();
    var control = app.Services.GetRequiredService<HardwareControlService>();
    var state = control.GetStateSnapshot();
    var urls = GetLanUrls(panelOptions.Port);

    ServiceLog.Info($"Started (Port={panelOptions.Port}, Admin={telemetry.IsAdministrator}, WMI={state.WmiAvailable}, Mock={panelOptions.MockMode}, Tray={!disableTray})");

    Console.WriteLine("============================================================");
    Console.WriteLine(" 蛟龙控制中心 - 平板网页平台 (Phase 2)");
    Console.WriteLine($" 运行模式 : {(panelOptions.MockMode ? "MOCK 模拟模式" : "真实硬件采集/控制")}");
    Console.WriteLine($" 管理员   : {(telemetry.IsAdministrator ? "是" : "否 (部分传感器/WMI/SMU 写入可能受限)")}");
    Console.WriteLine($" WMI 状态 : {(state.WmiAvailable ? "已连接" : "未就绪")}");
    Console.WriteLine($" 默认 PIN : {panelOptions.Pin}");
    Console.WriteLine(" 平板局域网访问地址:");
    foreach (var url in urls)
    {
        Console.WriteLine($"   -> {url}");
    }
    Console.WriteLine(" 安卓平板 USB 有线直连:");
    Console.WriteLine($"   -> adb reverse tcp:{panelOptions.Port} tcp:{panelOptions.Port}");
    Console.WriteLine($"   -> 平板浏览器访问 http://localhost:{panelOptions.Port}");
    Console.WriteLine("============================================================");
});

app.Lifetime.ApplicationStopping.Register(() => ServiceLog.Info("Application stopping..."));
app.Lifetime.ApplicationStopped.Register(() => ServiceLog.Info("Application stopped."));

try
{
    app.Run();
}
catch (Exception ex)
{
    ServiceLog.Error("Host terminated unexpectedly", ex);
    throw;
}
