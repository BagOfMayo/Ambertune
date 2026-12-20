using System.Diagnostics;

namespace Ambertune.Core;

/// <summary>Minimal thread-safe file logger for errors and notable events.</summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly object Gate = new();
    private static string? _file;

    /// <summary>The log file ("ambertune.log" in the data folder), or null before <see cref="Initialize"/>.</summary>
    public static string? FilePath { get { lock (Gate) { return _file; } } }

    public static void Initialize(string filePath)
    {
        lock (Gate)
        {
            _file = filePath;
            try
            {
                var info = new FileInfo(filePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Copy(filePath, filePath + ".old", overwrite: true);
                    File.Delete(filePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never take the app down.
            }
        }
    }

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message, Exception? exception = null) => Write("WARN", message, exception);

    public static void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private static void Write(string level, string message, Exception? exception)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        if (exception is not null)
        {
            line += Environment.NewLine + exception;
        }

        Debug.WriteLine(line);
        lock (Gate)
        {
            if (_file is null)
            {
                return;
            }

            try
            {
                File.AppendAllText(_file, line + Environment.NewLine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore: the log is best effort.
            }
        }
    }
}
