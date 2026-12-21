using System;
using System.Diagnostics;
using System.IO;

internal static class CrashDiagnostics
{
    private static StreamWriter writer;
    internal static string PathName { get; private set; }

    internal static void Start(string logTag = null)
    {
        try
        {
            string directory = AppDataPaths.Logs;
            Directory.CreateDirectory(directory);
            string safeTag = SanitizeTag(logTag);
            string fileName = string.IsNullOrEmpty(safeTag)
                ? "session-pid" + Environment.ProcessId + ".log"
                : "session-" + safeTag + "-pid" + Environment.ProcessId + ".log";
            PathName = Path.Combine(directory, fileName);
            writer = new StreamWriter(new FileStream(PathName, FileMode.Append,
                FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
            AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            {
                if (eventArgs.ExceptionObject is Exception ex) Failure(ex);
                else Mark("unhandled-failure");
            };
            Mark("start pid=" + Environment.ProcessId + " exe=" + Environment.ProcessPath);
        }
        catch { writer = null; }
    }

    private static string SanitizeTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "";
        char[] buf = new char[System.Math.Min(tag.Length, 32)];
        int n = 0;
        for (int i = 0; i < tag.Length && n < buf.Length; i++)
        {
            char c = tag[i];
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_')
                buf[n++] = c;
        }
        return n > 0 ? new string(buf, 0, n) : "";
    }

    internal static void Mark(string stage)
    {
        try { writer?.WriteLine(DateTimeOffset.Now.ToString("O") + " " + stage); }
        catch { }
    }

    internal static void Failure(Exception ex)
    {
        Mark("managed-failure " + ex.GetType().FullName + " " + ex.StackTrace);
    }

    internal static void Complete()
    {
        Mark("clean-exit");
        try { writer?.Dispose(); }
        catch { }
        writer = null;
    }
}
