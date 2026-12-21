using System.IO;

namespace AstroBeeXScreen;

/// <summary>Минимальный файловый лог для диагностики.</summary>
public static class Log
{
    private static readonly object _lock = new();
    public static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "astrobeexscreen.log");

    /// <summary>Ведение лога; синхронизируется с AppConfig.Logging (тумблер в UI).</summary>
    public static bool Enabled = true;

    public static void Info(string msg) => Write("INFO", msg);
    public static void Error(string msg) => Write("ERR ", msg);

    private static void Write(string level, string msg)
    {
        if (!Enabled) return;
        try
        {
            lock (_lock)
            {
                File.AppendAllText(Path, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}");
                // ограничиваем рост лога
                var fi = new FileInfo(Path);
                if (fi.Length > 512 * 1024)
                {
                    var lines = File.ReadAllLines(Path);
                    File.WriteAllLines(Path, lines.TakeLast(2000));
                }
            }
        }
        catch { }
    }
}