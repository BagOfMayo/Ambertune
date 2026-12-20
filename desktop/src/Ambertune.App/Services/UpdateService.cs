using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Ambertune.Core;
using Ambertune.Core.Settings;
using Ambertune.Core.Updates;

namespace Ambertune.App.Services;

/// <summary>
/// New versions: once a day after Ambertune starts (Settings › Updates can turn it off), and when "Check now" is
/// pressed, GitHub is asked for the newest release. A newer one shows a note with "Update now": its setup file is
/// downloaded and checked, Ambertune closes, the setup installs it quietly and opens Ambertune again.
/// </summary>
public sealed class UpdateService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(20);
    private static readonly TimeSpan FirstCheckAfter = TimeSpan.FromSeconds(8);

    private readonly UpdateCheck _check;
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly NotificationService _notes;
    private bool _updating;

    public UpdateService(HttpClient http, AppSettings settings, SettingsStore store, NotificationService notes)
    {
        _check = new UpdateCheck(http);
        _settings = settings;
        _store = store;
        _notes = notes;
        Instance = this;
    }

    /// <summary>The open profile's (Settings' Check now uses it).</summary>
    public static UpdateService? Instance { get; private set; }

    /// <summary>This Ambertune's version.</summary>
    public static Version Current => UpdateCheck.ParseVersion(ProblemReport.Version) ?? new Version(0, 0, 0);

    /// <summary>A little after starting: checks when it's on and the last check was a while ago.</summary>
    public async Task CheckAfterStartAsync()
    {
        if (!_settings.CheckForUpdates || _settings.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < CheckEvery)
        {
            return;
        }

        await Task.Delay(FirstCheckAfter);
        if (!_settings.CheckForUpdates || Instance != this)
        {
            return; // turned off meanwhile, or another profile is open now
        }

        try
        {
            var latest = await _check.LatestAsync();
            Checked();
            if (latest is not null && UpdateCheck.IsNewer(latest, Current))
            {
                Offer(latest);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException)
        {
            Log.Info($"The update check didn't get through: {ex.Message}"); // offline, say: it tries again next time
        }
    }

    /// <summary>Settings' "Check now": what it found, in words (and the note with Update now, when there's one).</summary>
    public async Task<string> CheckNowAsync()
    {
        try
        {
            var latest = await _check.LatestAsync();
            Checked();
            if (latest is null)
            {
                return $"You have Ambertune {ProblemReport.Version}. No versions are published yet.";
            }

            if (!UpdateCheck.IsNewer(latest, Current))
            {
                return $"You have the newest Ambertune ({ProblemReport.Version}).";
            }

            Offer(latest);
            return $"Ambertune {latest.Version} is out (you have {ProblemReport.Version}).";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException)
        {
            Log.Warn("Checking for updates failed.", ex);
            return "Couldn't reach GitHub. Check the internet connection and try again.";
        }
    }

    private void Checked()
    {
        _settings.LastUpdateCheckUtc = DateTime.UtcNow;
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Couldn't save when updates were checked.", ex);
        }
    }

    /// <summary>The note: "Ambertune 1.2.0 is out", with Update now; it stays until it's answered or closed.</summary>
    private void Offer(AppRelease release)
    {
        Log.Info($"Ambertune {release.Version} is out (this is {ProblemReport.Version}).");
        _notes.Show($"Ambertune {release.Version} is out. Update now? Ambertune closes for a moment and opens again.",
            actionText: "Update now", action: () => UpdateAsync(release), stay: true);
    }

    /// <summary>Downloads the setup, then closes Ambertune and lets the setup install it and open Ambertune again.</summary>
    public async Task UpdateAsync(AppRelease release)
    {
        if (_updating)
        {
            return;
        }

        _updating = true;
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "Ambertune-update");
            TryClear(folder);
            _notes.Show($"Downloading Ambertune {release.Version}…", stay: true);
            var shown = -1;
            var progress = new Progress<double>(part =>
            {
                var percent = (int)(part * 100);
                if (percent != shown && percent % 5 == 0)
                {
                    shown = percent;
                    _notes.Show($"Downloading Ambertune {release.Version}… {percent}%", stay: true);
                }
            });
            var setup = await _check.DownloadAsync(release, folder, progress);
            Log.Info($"Downloaded {release.SetupName}; Ambertune closes for the setup.");
            _notes.Show($"Installing Ambertune {release.Version}…", stay: true);

            // The setup waits for this Ambertune to end, installs quietly (a small progress window shows), and opens it again.
            var start = new ProcessStartInfo(setup) { UseShellExecute = false };
            foreach (var argument in new[] { "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE", $"/WAITPID={Environment.ProcessId}" })
            {
                start.ArgumentList.Add(argument);
            }

            Process.Start(start)?.Dispose();
            if (Application.Current?.MainWindow is MainWindow main)
            {
                main.Quit();
            }
            else
            {
                Application.Current?.Shutdown();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException
                                       or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Log.Warn("Updating failed.", ex);
            _notes.Show($"Couldn't update: {ex.Message}", isError: true, actionText: "Open the page", action: () =>
            {
                OpenPage(release.PageUrl);
                return Task.CompletedTask;
            }, stay: true);
        }
        finally
        {
            _updating = false;
        }
    }

    private static void OpenPage(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn("Could not open the browser", ex);
        }
    }

    private static void TryClear(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Info($"An older update download couldn't be removed: {ex.Message}");
        }
    }
}
