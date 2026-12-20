using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Ambertune.Core;

namespace Ambertune.App.Services;

/// <summary>
/// "Report a problem" (Settings › Help): opens the log or its folder, and puts the details someone needs to help
/// (Ambertune and Windows versions, the latest warnings and errors from the log) into one text to paste.
/// </summary>
public static class ProblemReport
{
    /// <summary>How many of the latest warnings and errors go into the details.</summary>
    public const int RecentProblems = 20;

    public static string? LogFile => Log.FilePath;

    public static bool LogExists => LogFile is { } file && File.Exists(file);

    /// <summary>"1.0.0".</summary>
    public static string Version
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(ProblemReport).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                // The build adds "+<commit>" to it; that part says nothing to people.
                var plus = informational.IndexOf('+');
                return plus > 0 ? informational[..plus] : informational;
            }

            return assembly.GetName().Version?.ToString(3) ?? "unknown";
        }
    }

    /// <summary>Opens the log in the app that opens .log files (Notepad, normally). False when there's no log or it fails.</summary>
    public static bool OpenLog()
    {
        if (!LogExists)
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(LogFile!) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // No app for .log files: Notepad always is there.
            try
            {
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{LogFile}\"") { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception again) when (again is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Log.Warn("Could not open the log", again);
                return false;
            }
        }
    }

    /// <summary>Opens the log's folder with the log selected (or just the folder, when there's no log yet).</summary>
    public static bool OpenLogFolder()
    {
        if (LogFile is not { } file)
        {
            return false;
        }

        try
        {
            var start = File.Exists(file)
                ? new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"")
                : new ProcessStartInfo("explorer.exe", $"\"{Path.GetDirectoryName(file)}\"");
            start.UseShellExecute = true;
            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("Could not open the log's folder", ex);
            return false;
        }
    }

    /// <summary>
    /// The details to paste into a problem report: versions, Windows, and the latest warnings and errors. The user's
    /// Windows user folder is written as %USERPROFILE%, so their name doesn't go along.
    /// </summary>
    public static string Details()
    {
        var text = new StringBuilder();
        text.AppendLine("Ambertune problem details");
        text.AppendLine($"Ambertune: {Version}");
        text.AppendLine($"Windows: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        text.AppendLine($".NET: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
        text.AppendLine($"Screen scale: {ScreenScale()}");
        text.AppendLine($"Language: {System.Globalization.CultureInfo.CurrentCulture.Name}");
        text.AppendLine($"Copied: {DateTime.Now:yyyy-MM-dd HH:mm}");
        text.AppendLine();

        var problems = LatestProblems(RecentProblems);
        if (problems.Count == 0)
        {
            text.AppendLine("No warnings or errors in the log.");
        }
        else
        {
            text.AppendLine($"Latest warnings and errors ({problems.Count}):");
            foreach (var problem in problems)
            {
                text.AppendLine(problem);
            }
        }

        return HideUserFolder(text.ToString().TrimEnd() + Environment.NewLine);
    }

    /// <summary>The last <paramref name="count"/> WARN/ERROR entries of the log (with their exception lines), oldest first.</summary>
    public static List<string> LatestProblems(int count)
    {
        var entries = new List<string>();
        if (!LogExists)
        {
            return entries;
        }

        string[] lines;
        try
        {
            // The log is still being written to: share it.
            using var stream = new FileStream(LogFile!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            lines = reader.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return entries;
        }

        StringBuilder? current = null;
        foreach (var line in lines)
        {
            if (IsEntryStart(line))
            {
                if (current is not null)
                {
                    entries.Add(current.ToString().TrimEnd());
                }

                current = line.Contains(" [WARN] ", StringComparison.Ordinal) || line.Contains(" [ERROR] ", StringComparison.Ordinal)
                    ? new StringBuilder(line)
                    : null;
            }
            else if (current is not null && line.Length > 0)
            {
                // An exception's lines; the stack trace is cut short, the first lines say most.
                if (current.Length < 4000)
                {
                    current.AppendLine().Append(line);
                }
            }
        }

        if (current is not null)
        {
            entries.Add(current.ToString().TrimEnd());
        }

        return entries.Count > count ? entries.GetRange(entries.Count - count, count) : entries;
    }

    /// <summary>"2026-11-30 14:05:12.345 [INFO] ..." starts an entry.</summary>
    private static bool IsEntryStart(string line) =>
        line.Length > 25 && char.IsDigit(line[0]) && line[4] == '-' && line[10] == ' ' && line[23] == ' ' && line[24] == '[';

    private static string HideUserFolder(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home) ? text : text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    private static string ScreenScale()
    {
        // The main window, or any open Ambertune window (Settings, when it's the one asking).
        var windows = System.Windows.Application.Current?.Windows.Cast<System.Windows.Window>() ?? [];
        foreach (var window in windows.Prepend(System.Windows.Application.Current?.MainWindow))
        {
            if (window is not null && System.Windows.PresentationSource.FromVisual(window) is { CompositionTarget: { } target })
            {
                return $"{target.TransformToDevice.M11 * 100:0}%";
            }
        }

        return "unknown";
    }
}
