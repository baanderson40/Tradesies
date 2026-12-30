using System;
using System.Collections.Generic;

namespace Tradesies;

/// <summary>Logging: forwards to Dalamud's plugin log and keeps a ring buffer shown in the Log tab.</summary>
public static class Log
{
    private const int MaxLines = 1000;
    private static readonly object Gate = new();
    private static readonly List<string> Lines = [];

    /// <summary>When off, Debug lines are not recorded (Info/Warn/Error always are).</summary>
    public static bool DebugEnabled { get; set; } = true;

    public static void Debug(string msg) { if (DebugEnabled) Write("DBG", msg, m => Plugin.Log.Debug(m)); }
    public static void Info(string msg) => Write("INF", msg, m => Plugin.Log.Information(m));
    public static void Warn(string msg) => Write("WRN", msg, m => Plugin.Log.Warning(m));
    public static void Error(string msg, Exception? ex = null)
    {
        Write("ERR", ex == null ? msg : $"{msg}: {ex}", m => Plugin.Log.Error(m));
    }

    private static void Write(string level, string msg, Action<string> sink)
    {
        // Dalamud already tags the plugin name. Braces are escaped because the message is used as the template.
        sink(msg.Replace("{", "{{").Replace("}", "}}"));
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {msg}";
        lock (Gate)
        {
            Lines.Add(line);
            if (Lines.Count > MaxLines) Lines.RemoveRange(0, Lines.Count - MaxLines);
        }
    }

    public static string[] Snapshot()
    {
        lock (Gate) return Lines.ToArray();
    }

    public static void Clear()
    {
        lock (Gate) Lines.Clear();
    }
}
