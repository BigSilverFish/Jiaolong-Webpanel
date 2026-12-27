namespace JiaoLongWebPanel.Services;

public static class ServiceLog
{
    private static readonly object Sync = new();
    private static string _logPath = Path.Combine(AppContext.BaseDirectory, "panel-service.log");
    private const long MaxBytes = 512 * 1024;

    public static string LogPath => _logPath;

    public static void Initialize(string contentRoot)
    {
        _logPath = Path.Combine(contentRoot, "panel-service.log");
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message}: {ex}";
        Write("ERROR", full);
    }

    private static void Write(string level, string message)
    {
        lock (Sync)
        {
            try
            {
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length > MaxBytes)
                {
                    var backup = _logPath + ".old";
                    File.Move(_logPath, backup, overwrite: true);
                }

                var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(_logPath, line);
            }
            catch
            {
                // Logging must never throw.
            }
        }
    }
}
