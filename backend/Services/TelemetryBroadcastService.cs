using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using JiaoLongWebPanel.Models;
using Microsoft.Extensions.Options;

namespace JiaoLongWebPanel.Services;

public sealed class TelemetryBroadcastService : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<Guid, WebSocket> _clients = new();
    private readonly TelemetryService _telemetry;
    private readonly HardwareControlService _control;
    private readonly PinAuthService _auth;
    private readonly FanCurveService _fanCurve;
    private readonly TuningService _tuning;
    private readonly PanelOptions _options;
    private readonly ILogger<TelemetryBroadcastService> _logger;

    public TelemetryBroadcastService(
        TelemetryService telemetry,
        HardwareControlService control,
        PinAuthService auth,
        FanCurveService fanCurve,
        TuningService tuning,
        IOptions<PanelOptions> options,
        ILogger<TelemetryBroadcastService> logger)
    {
        _telemetry = telemetry;
        _control = control;
        _auth = auth;
        _fanCurve = fanCurve;
        _tuning = tuning;
        _options = options.Value;
        _logger = logger;
    }

    public async Task HandleClientAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();

        try
        {
            var initialPayload = BuildPacketBytes();
            using (var initCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                initCts.CancelAfter(TimeSpan.FromSeconds(2));
                await socket.SendAsync(initialPayload, WebSocketMessageType.Text, true, initCts.Token);
            }

            _clients[id] = socket;
            _logger.LogInformation("WebSocket client connected ({ClientId}). Active: {Count}", id, _clients.Count);

            var recvBuffer = new byte[1024];
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(recvBuffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown requested or initial send timed out.
        }
        catch (WebSocketException)
        {
            // Client disconnected abruptly.
        }
        finally
        {
            _clients.TryRemove(id, out _);
            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", closeCts.Token);
                }
                catch
                {
                    try { socket.Abort(); } catch { }
                }
            }
            _logger.LogInformation("WebSocket client disconnected ({ClientId}). Active: {Count}", id, _clients.Count);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Clamp(_options.TelemetryIntervalMs, 250, 5000));
        using var timer = new PeriodicTimer(interval);

        _telemetry.Sample(_control.GetStateSnapshot());

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var state = _control.GetStateSnapshot();
                    _telemetry.Sample(state);

                    if (_clients.IsEmpty)
                    {
                        continue;
                    }

                    var bytes = BuildPacketBytes();
                    var sendTasks = _clients.Select(kvp => SendToClientAsync(kvp.Key, kvp.Value, bytes, stoppingToken));
                    await Task.WhenAll(sendTasks);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Telemetry broadcast loop error.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task SendToClientAsync(Guid clientId, WebSocket socket, ReadOnlyMemory<byte> bytes, CancellationToken stoppingToken)
    {
        if (socket.State != WebSocketState.Open)
        {
            _clients.TryRemove(clientId, out _);
            return;
        }

        try
        {
            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            sendCts.CancelAfter(TimeSpan.FromSeconds(2));
            await socket.SendAsync(bytes, WebSocketMessageType.Text, true, sendCts.Token);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
        catch (Exception ex)
        {
            _clients.TryRemove(clientId, out _);
            try { socket.Abort(); } catch { }
            _logger.LogDebug(ex, "Removed stalled or disconnected WebSocket client ({ClientId}).", clientId);
        }
    }

    private ReadOnlyMemory<byte> BuildPacketBytes()
    {
        var packet = new TelemetryStreamPacket(
            "telemetry",
            _telemetry.LatestSnapshot,
            _control.GetStateSnapshot(),
            _auth.WriteUnlocked,
            _fanCurve.GetStatus(),
            _tuning.GetState());
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet, JsonOptions));
    }
}
