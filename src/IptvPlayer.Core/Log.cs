using System.Text;

namespace IptvPlayer.Core;

/// <summary>
/// Small file log, one file per day in %LOCALAPPDATA%\IptvPlayer\logs. Every line goes through
/// <see cref="Scrub"/> so credentials never reach the disk.
/// </summary>
public static class Log
{
    private static readonly Lock Gate = new();
    private static string? _dir;

    /// <summary>Replaced after login with one that also knows the account's password.</summary>
    public static Func<string, string> Scrub { get; set; } = s => Secrets.Redact(s);

    public static string? Directory => _dir;

    public static void Init(string dir)
    {
        _dir = dir;
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            foreach (var old in new DirectoryInfo(dir).GetFiles("app-*.log"))
            {
                if (old.LastWriteTime < DateTime.Now.AddDays(-7)) old.Delete();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERRO", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        if (_dir is null) return;
        var line = new StringBuilder()
            .Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').Append(level).Append(' ').Append(message);
        if (ex is not null) line.Append(" | ").Append(ex.GetType().Name).Append(": ").Append(ex.Message);

        string text;
        try { text = Scrub(line.ToString()); }
        catch { text = Secrets.Redact(line.ToString()); }

        lock (Gate)
        {
            try
            {
                File.AppendAllText(Path.Combine(_dir, $"app-{DateTime.Now:yyyyMMdd}.log"), text + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
