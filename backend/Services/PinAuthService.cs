using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using JiaoLongWebPanel.Models;
using Microsoft.Extensions.Options;

namespace JiaoLongWebPanel.Services;

public sealed class PinAuthService
{
    private readonly PanelOptions _options;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _tokens = new();
    private readonly object _lock = new();

    public bool WriteUnlocked { get; private set; }

    public PinAuthService(IOptions<PanelOptions> options)
    {
        _options = options.Value;
        WriteUnlocked = _options.DefaultWriteUnlocked;
    }

    public UnlockResponse Unlock(string pin)
    {
        var expected = Encoding.UTF8.GetBytes(_options.Pin ?? "1234");
        var actual = Encoding.UTF8.GetBytes(pin ?? string.Empty);

        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            return new UnlockResponse(false, null, WriteUnlocked, "PIN 码错误");
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _tokens[token] = DateTimeOffset.UtcNow.AddHours(24);
        lock (_lock)
        {
            WriteUnlocked = true;
        }

        return new UnlockResponse(true, token, true, "已解锁控制权限");
    }

    public void Lock()
    {
        lock (_lock)
        {
            WriteUnlocked = false;
            _tokens.Clear();
        }
    }

    public bool AuthorizeWrite(HttpContext httpContext, out string reason)
    {
        if (!WriteUnlocked)
        {
            reason = "控制面板处于安全锁定状态，请先输入 PIN 解锁。";
            return false;
        }

        var token = httpContext.Request.Headers["X-Panel-Token"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(token) || !_tokens.TryGetValue(token, out var expiresAt))
        {
            reason = "缺少或无效的控制令牌，请重新输入 PIN 解锁。";
            return false;
        }

        if (expiresAt < DateTimeOffset.UtcNow)
        {
            _tokens.TryRemove(token, out _);
            reason = "控制令牌已过期，请重新输入 PIN 解锁。";
            return false;
        }

        reason = string.Empty;
        return true;
    }
}
