using System.Text;

namespace Qcmp;

internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    /// <summary>The log of this start, "" = there is none (yet).</summary>
    public static string FileName { get; private set; } = "";

    public static void Init(string dir, string tag)
    {
        var logDir = Environment.GetEnvironmentVariable("QCMP_LOG_DIR");
        if (string.IsNullOrEmpty(logDir)) logDir = Path.Combine(dir, "logs");
        try { Directory.CreateDirectory(logDir); }
        catch (Exception) { logDir = Path.Combine(Path.GetTempPath(), "QCMP", "logs"); Directory.CreateDirectory(logDir); }
        // One file per game start: keep the newest few.
        try
        {
            foreach (var old in new DirectoryInfo(logDir).GetFiles("qcmp-*.log").OrderByDescending(f => f.LastWriteTimeUtc).Skip(29))
                old.Delete();
        }
        catch (Exception) { }
        var path = Path.Combine(logDir, $"qcmp-{tag}-{Environment.ProcessId}.log");
        _writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false))
        {
            AutoFlush = true
        };
        FileName = path;
        Info($"log started: {path}");
        Private(Environment.UserName);
    }

    /// <summary>A line that says: what follows is a name or an address.</summary>
    public const string PrivateLine = "private: ";
    private static readonly HashSet<string> Known = [];

    /// <summary>For names and typed addresses that get into the log. Each is also said once in a line of its own: LogPack takes them out
    /// of what players send to others, wherever they are.</summary>
    public static string Private(string what)
    {
        lock (Gate)
            if (_writer != null && what.Length > 0 && Known.Add(what)) Info(PrivateLine + what);
        return what;
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERR ", msg);
    public static void Error(string msg, Exception e) => Write("ERR ", $"{msg}: {e}");

    private static void Write(string level, string msg)
    {
        lock (Gate)
        {
            try { _writer?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{level}] [t{Environment.CurrentManagedThreadId}] {msg}"); }
            catch (IOException) { } // a full disk doesn't stop the game
        }
    }
}
