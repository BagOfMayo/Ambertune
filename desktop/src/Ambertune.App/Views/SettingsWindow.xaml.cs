using Ambertune.Core.Pairing;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Covers;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;
using Ambertune.Core.Settings;
using Ambertune.App.Controls;

namespace Ambertune.App.Views;

/// <summary>
/// App settings: the theme (shown as soon as it's chosen; Cancel goes back), evening out the volume, picking up where you
/// left off, global shortcuts, how "Save and rename" names files, how long album and artist pictures are kept after
/// their album or artist left, and backup and restore.
/// </summary>
public partial class SettingsWindow : Window
{
    // Marks an error message about the file name pattern (it goes once the pattern is fixed).
    private const string PatternBoxTag = "pattern";

    // Marks an error message about the silence level.
    private const string SilenceLevelTag = "silence";

    private readonly ICoverStorage _storage;
    private readonly AppSettings _settings;
    private readonly BackupActions _backup;
    private readonly Dictionary<GlobalAction, ShortcutBox> _shortcutBoxes = [];

    private SettingsWindow(Window? owner, AppSettings settings, ICoverStorage storage, int songsToMeasure, BackupActions backup, string? section)
    {
        InitializeComponent();
        AddBigCoverTabs();
        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _storage = storage;
        _settings = settings;
        _backup = backup;
        BuildShortcutRows(); // before ShowValues, which fills the boxes
        WatchSectionFocus();
        ShowValues(settings);
        ShowLastBackup();
        ShowPhones();
        if (PhoneLink.Instance is { } link)
        {
            EventHandler changed = (_, _) => ShowPhones();
            link.Changed += changed;
            Closed += (_, _) => link.Changed -= changed;
        }

        ShowProblemSection();
        SystemThemeHint.Text = "Same as Windows follows the app mode chosen in Windows Settings › Personalization › Colors " +
                               $"(now {(Theme.WindowsUsesLightApps() ? "light" : "dark")}), also when it changes.";
        MaxHeight = Math.Max(400, SystemParameters.WorkArea.Height - 40);
        ScreenFit.Apply(this, byTop: true); // near the top of Ambertune's window; a section folding out grows it downwards, never off the screen (it scrolls then)
        if (songsToMeasure > 0 && settings.NormalizeLoudness)
        {
            NormalizeHint.Text += $" Each song is measured once, in the background ({songsToMeasure:N0} to go); until then it plays as recorded.";
        }
        PatternFields.ItemsSource = FileNamePattern.Fields.Select(f => new { f.Field, f.Label, Token = $"{{{f.Field}}}" }).ToList();
        DaysBox.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        // Only digits: the minus is written before the box. "-" and "+" keys never reach the check box around it
        // (a WPF check box unticks on "-" and ticks on "+"), and a pasted "-60" comes in as 60.
        SilenceLevelBox.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        SilenceLevelBox.TextChanged += (_, _) => ShowSilenceNow();
        ShowSilenceNow();
        SilenceLevelBox.PreviewKeyDown += (_, e) => e.Handled |= e.Key is Key.OemMinus or Key.Subtract or Key.OemPlus or Key.Add;
        DataObject.AddPastingHandler(SilenceLevelBox, (_, e) =>
        {
            e.CancelCommand();
            if (e.DataObject.GetData(DataFormats.UnicodeText) is string text)
            {
                SilenceLevelBox.SelectedText = new string(text.Where(char.IsAsciiDigit).Take(2).ToArray());
                SilenceLevelBox.CaretIndex = SilenceLevelBox.SelectionStart + SilenceLevelBox.SelectionLength;
                SilenceLevelBox.SelectionLength = 0;
            }
        });
        Closed += (_, _) => LevelPreview.Stop();
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        DialogBackdrop.CloseOnClickOutside(this, () => DialogResult = false); // a click on Ambertune itself: like Cancel
        Loaded += async (_, _) =>
        {
            if (section is not null)
            {
                OpenSection(section);
            }

            await ShowStorageAsync(null);
        };
    }

    /// <summary>The sections, folded at first: heading → its toggle.</summary>
    private IEnumerable<System.Windows.Controls.Primitives.ToggleButton> Sections =>
        [AppearanceSection, PlaybackSection, ShortcutsSection, RenamingSection, KeptSection, BackupSection, UpdatesSection, HelpSection];

    /// <summary>Every section (Your phone too), top to bottom.</summary>
    private IEnumerable<System.Windows.Controls.Primitives.ToggleButton> AllSections =>
        [AppearanceSection, PlaybackSection, ShortcutsSection, RenamingSection, KeptSection, BackupSection, PhoneSection, UpdatesSection, HelpSection];

    private System.Windows.Controls.Primitives.ToggleButton? _pinned;

    /// <summary>
    /// Pins the heading of the open section you're scrolling through (its heading gone off the top) at the top, so it
    /// can be folded without scrolling back; the end of the section pushes it away.
    /// </summary>
    private void OnSettingsScrolled(object sender, ScrollChangedEventArgs e) => ShowPinnedSection();

    /// <summary>
    /// The heading clicked (or reached with the keyboard) last is the chosen one: gold while its section is open, even
    /// while its settings are changed. The pinned copy follows it.
    /// </summary>
    private void WatchSectionFocus()
    {
        foreach (var toggle in AllSections)
        {
            toggle.Click += (_, _) => ChooseSection(toggle);
            toggle.GotKeyboardFocus += (_, _) => ChooseSection(toggle);
        }
    }

    private void ChooseSection(System.Windows.Controls.Primitives.ToggleButton chosen)
    {
        foreach (var toggle in AllSections)
        {
            toggle.Tag = toggle == chosen ? "lit" : null;
        }

        ShowPinnedSection();
    }

    private void ShowPinnedSection()
    {
        _pinned = null;
        var push = 0.0;
        var height = PinnedSectionBar.ActualHeight > 0 ? PinnedSectionBar.ActualHeight : 48;
        foreach (var toggle in AllSections)
        {
            if (toggle.IsChecked != true || toggle.Visibility != Visibility.Visible
                || FindName(toggle.Name + "Body") is not FrameworkElement { Visibility: Visibility.Visible } body)
            {
                continue;
            }

            var top = toggle.TranslatePoint(new Point(0, 0), SettingsScroller).Y;
            var bottom = body.TranslatePoint(new Point(0, body.ActualHeight), SettingsScroller).Y;
            if (top + toggle.ActualHeight / 2 < 0 && bottom > height)
            {
                _pinned = toggle;
                push = Math.Min(0, bottom - height - 8);
                break;
            }
        }

        if (_pinned is null)
        {
            PinnedSectionBar.Visibility = Visibility.Collapsed;
            return;
        }

        PinnedSectionHeader.Content = _pinned.Content;
        PinnedSectionHeader.Tag = _pinned.Tag; // gold like the heading it stands for
        System.Windows.Automation.AutomationProperties.SetName(PinnedSectionHeader, "Fold " + _pinned.Content);
        PinnedSectionPush.Y = push;
        // Over the list only, not its scroll bar.
        PinnedSectionBar.Margin = new Thickness(24, 0, 24 + Math.Max(0, SettingsScroller.ActualWidth - SettingsScroller.ViewportWidth), 0);
        PinnedSectionBar.Visibility = Visibility.Visible;
    }

    private void OnPinnedSectionClick(object sender, RoutedEventArgs e)
    {
        PinnedSectionHeader.IsChecked = true; // it always shows an open section
        if (_pinned is not { } toggle)
        {
            return;
        }

        // The folded section's heading at the top, where you were.
        var offset = SettingsScroller.VerticalOffset + toggle.TranslatePoint(new Point(0, 0), SettingsScroller).Y;
        toggle.IsChecked = false;
        SettingsScroller.UpdateLayout();
        SettingsScroller.ScrollToVerticalOffset(offset);
        ShowPinnedSection();
        toggle.Focus();
    }

    /// <summary>Unfolds the section with this heading and scrolls it into view.</summary>
    public void OpenSection(string title)
    {
        var toggle = Sections.FirstOrDefault(t => (t.Content as string) == title);
        if (toggle is null)
        {
            return;
        }

        toggle.IsChecked = true;
        Dispatcher.BeginInvoke(() =>
        {
            toggle.BringIntoView(new Rect(0, 0, toggle.ActualWidth, 300)); // the heading, and some of what's under it
            toggle.Focus();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Shows the settings; when the user saves, applies them to <paramref name="settings"/> and returns true.</summary>
    /// <param name="section">A section to open at ("Global shortcuts"), or null.</param>
    public static bool Edit(Window? owner, AppSettings settings, ICoverStorage storage, int songsToMeasure, BackupActions backup, string? section = null)
    {
        // Let Ambertune's own shortcuts go first: the boxes must get the keys, and keys Ambertune holds aren't "taken".
        var hotkeys = GlobalHotkeys.Instance;
        hotkeys?.Suspend();
        try
        {
            var window = new SettingsWindow(owner, settings, storage, songsToMeasure, backup, section);
            if (window.ShowDialog() != true)
            {
                Theme.Apply(settings.Theme, settings.Accent); // the theme and accent being tried out go back
                return false;
            }

            settings.GlobalShortcuts = GlobalShortcuts.ToSetting(window.ChosenShortcuts);
            settings.Theme = window.ChosenTheme;
            settings.Accent = window.ChosenAccent;
            settings.UnusedCoverDays = window.DeleteRightAwayOption.IsChecked == true ? 0 : window.Days!.Value;
            settings.NormalizeLoudness = window.NormalizeOption.IsChecked == true;
            settings.ResumePlayback = window.ResumeOption.IsChecked == true;
            settings.SkipSilence = window.SkipSilenceOption.IsChecked == true;
            settings.SilenceFollowsVolume = window.SilenceFollowsVolumeOption.IsChecked == true;
            settings.SkipSpikes = window.SkipSpikesOption.IsChecked == true;
            settings.CrossfadeSeconds = (int)Math.Round(window.CrossfadeSlider.Value);
            settings.CrossfadeKeepAlbums = window.CrossfadeKeepAlbumsOption.IsChecked == true;
            settings.ShowTrayIcon = window.TrayIconOption.IsChecked == true;
            settings.DiscordPresence = window.DiscordOption.IsChecked == true;
            settings.CheckForUpdates = window.UpdatesOption.IsChecked == true;
            settings.CloseToTray = settings.ShowTrayIcon && window.CloseToTrayOption.IsChecked == true;
            settings.CoverColours = window.CoverColoursOption.IsChecked == true;
            settings.AccentTitles = window.AccentTitlesOption.IsChecked == true;
            settings.AccentTitlesSongLists = window.AccentTitlesListsOption.IsChecked == true;
            settings.AccentTitlesSongPage = window.AccentTitlesPageOption.IsChecked == true;
            settings.CoverGlow = window.CoverGlowOption.IsChecked == true;
            settings.CoverGlowSongPage = window.CoverGlowSongOption.IsChecked == true;
            settings.CoverGlowAlbumPage = window.CoverGlowAlbumOption.IsChecked == true;
            settings.CoverGlowPlaylistPage = window.CoverGlowPlaylistOption.IsChecked == true;
            settings.CoverGlowArtistPage = window.CoverGlowArtistOption.IsChecked == true;
            settings.CoverGlowPlayingSong = window.CoverGlowPlayingOption.IsChecked == true;
            settings.CoverGlowMiniPlayer = window.CoverGlowMiniOption.IsChecked == true;
            settings.CoverGlowBigCover = window.CoverGlowBigCoverOption.IsChecked == true;
            settings.TintPlaylistIcons = window.TintPlaylistIconsOption.IsChecked == true;
            settings.ShowStarsInLists = window.StarsInListsOption.IsChecked == true;
            settings.NavigationOnTop = window.NavigationTopOption.IsChecked == true;
            settings.ShowBigCover = window.BigCoverOption.IsChecked == true;
            settings.BigCoverOnSongPage = window.BigCoverSongPageOption.IsChecked == true;
            settings.BigCoverOffTabs = window.BigCoverTabsGrid.Children.OfType<CheckBox>()
                .Where(box => box.Tag is string && box.IsChecked != true).Select(box => (string)box.Tag).ToList();
            settings.ShowStarsInPlayerBar = window.StarsInPlayerBarOption.IsChecked == true;
            settings.ShowLikesInLists = window.LikesInListsOption.IsChecked == true;
            settings.ShowLikesInPlayerBar = window.LikesInPlayerBarOption.IsChecked == true;
            settings.SilenceLevelDb = SilenceLevel.Parse(window.SilenceLevelBox.Text) ?? settings.SilenceLevelDb;
            var pattern = window.PatternBox.Text.Trim();
            settings.RenamePattern = pattern == FileNamePattern.Default ? null : pattern;
            return true;
        }
        finally
        {
            hotkeys?.Resume(); // registered again, as now set
        }
    }

    // A tick for each tab the big cover can show on.
    private void AddBigCoverTabs()
    {
        var style = (Style)FindResource("OptionCheckBoxStyle");
        var index = 0;
        foreach (var (key, name) in BigCoverTabs.All)
        {
            var box = new CheckBox { Style = style, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 6, 6), Content = name, Tag = key };
            System.Windows.Automation.AutomationProperties.SetName(box, "Big cover on the " + name + " tab");
            if (key == "Tools")
            {
                box.ToolTip = "Video to MP3, Find duplicates, Hidden songs, Keyboard shortcuts";
            }
            else if (key == "Playlists")
            {
                box.ToolTip = "A playlist's page and the page with all of them";
            }

            Place(box, index++, 1);
        }

        // A song's page: a tick like the tabs', but its own setting (off unless turned on: the page has the cover).
        BigCoverSongPageOption = new CheckBox { Style = style, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 6, 6), Content = "Song page" };
        System.Windows.Automation.AutomationProperties.SetName(BigCoverSongPageOption, "Big cover on a song's page");
        BigCoverSongPageOption.ToolTip = "Beside a song's own page (it shows the song's cover at the top too)";
        Place(BigCoverSongPageOption, index, 2); // as wide as two ticks: its name fits
    }

    // Puts a tick at the next place of the big cover's four-column grid, spanning one or two columns.
    private void Place(CheckBox box, int index, int span)
    {
        var row = index / 4;
        while (BigCoverTabsGrid.RowDefinitions.Count <= row)
        {
            BigCoverTabsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        Grid.SetRow(box, row);
        Grid.SetColumn(box, index % 4);
        Grid.SetColumnSpan(box, span);
        BigCoverTabsGrid.Children.Add(box);
    }

    private CheckBox BigCoverSongPageOption { get; set; } = null!;

    // Puts the settings into the controls (again after a restore brought settings back: Save and Cancel both keep those).
    private void ShowValues(AppSettings settings)
    {
        ShowAppearance(settings);
        ShowPlayback(settings);
        ShowShortcutValues(settings);
        ShowRenaming(settings);
        ShowKept(settings);
        ShowUpdates(settings);
    }

    // "Reset to defaults" at the bottom of a section: its controls show the settings as they are at first (Save keeps them).
    private void OnResetSection(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        switch ((sender as FrameworkElement)?.Tag as string)
        {
            case "Appearance":
                ShowAppearance(defaults);
                break;
            case "Playback":
                ShowPlayback(defaults);
                break;
            case "Renaming":
                ShowRenaming(defaults);
                break;
            case "Kept":
                ShowKept(defaults);
                break;
            case "Updates":
                ShowUpdates(defaults);
                break;
        }
    }

    private void ShowAppearance(AppSettings settings)
    {
        (settings.Theme switch { AppTheme.Light => LightThemeOption, AppTheme.System => SystemThemeOption, _ => DarkThemeOption }).IsChecked = true;
        ShowAccent(settings.Accent);
        CoverColoursOption.IsChecked = settings.CoverColours;
        AccentTitlesOption.IsChecked = settings.AccentTitles;
        AccentTitlesListsOption.IsChecked = settings.AccentTitlesSongLists;
        AccentTitlesPageOption.IsChecked = settings.AccentTitlesSongPage;
        CoverGlowOption.IsChecked = settings.CoverGlow;
        CoverGlowSongOption.IsChecked = settings.CoverGlowSongPage;
        CoverGlowAlbumOption.IsChecked = settings.CoverGlowAlbumPage;
        CoverGlowPlaylistOption.IsChecked = settings.CoverGlowPlaylistPage;
        CoverGlowArtistOption.IsChecked = settings.CoverGlowArtistPage;
        CoverGlowPlayingOption.IsChecked = settings.CoverGlowPlayingSong;
        CoverGlowMiniOption.IsChecked = settings.CoverGlowMiniPlayer;
        CoverGlowBigCoverOption.IsChecked = settings.CoverGlowBigCover;
        TintPlaylistIconsOption.IsChecked = settings.TintPlaylistIcons;
        StarsInListsOption.IsChecked = settings.ShowStarsInLists;
        NavigationTopOption.IsChecked = settings.NavigationOnTop;
        NavigationSideOption.IsChecked = !settings.NavigationOnTop;
        BigCoverOption.IsChecked = settings.ShowBigCover;
        BigCoverSongPageOption.IsChecked = settings.BigCoverOnSongPage;
        foreach (var box in BigCoverTabsGrid.Children.OfType<CheckBox>().Where(box => box.Tag is string))
        {
            box.IsChecked = !settings.BigCoverOffTabs.Contains((string)box.Tag, StringComparer.OrdinalIgnoreCase);
        }
        StarsInPlayerBarOption.IsChecked = settings.ShowStarsInPlayerBar;
        LikesInListsOption.IsChecked = settings.ShowLikesInLists;
        LikesInPlayerBarOption.IsChecked = settings.ShowLikesInPlayerBar;
    }

    private void ShowPlayback(AppSettings settings)
    {
        (settings.NormalizeLoudness ? NormalizeOption : AsRecordedOption).IsChecked = true;
        ResumeOption.IsChecked = settings.ResumePlayback;
        SkipSilenceOption.IsChecked = settings.SkipSilence;
        SilenceFollowsVolumeOption.IsChecked = settings.SilenceFollowsVolume;
        SilenceLevelBox.Text = Math.Abs(settings.SilenceLevelDb).ToString(CultureInfo.InvariantCulture); // the minus is before the box
        SkipSpikesOption.IsChecked = settings.SkipSpikes;
        CrossfadeSlider.Value = Math.Clamp(settings.CrossfadeSeconds, 0, 12);
        ShowCrossfade();
        CrossfadeKeepAlbumsOption.IsChecked = settings.CrossfadeKeepAlbums;
        TrayIconOption.IsChecked = settings.ShowTrayIcon;
        DiscordOption.IsChecked = settings.DiscordPresence;
        if (!Services.DiscordUpdates.IsAvailable)
        {
            DiscordOption.IsEnabled = false;
            DiscordHint.Text = "Not ready in this version yet: Ambertune still needs its Discord application id.";
        }
        CloseToTrayOption.IsChecked = settings.CloseToTray;
        CloseToTrayOption.IsEnabled = settings.ShowTrayIcon;
        if (IsLoaded)
        {
            ShowSilenceNow();
        }
    }

    private void ShowShortcutValues(AppSettings settings)
    {
        foreach (var (action, hotkey) in GlobalShortcuts.All(settings))
        {
            if (_shortcutBoxes.TryGetValue(action, out var box))
            {
                box.Hotkey = hotkey;
            }
        }

        CheckShortcuts();
    }

    private void ShowRenaming(AppSettings settings) => PatternBox.Text = FileNamePattern.OrDefault(settings.RenamePattern);

    private void ShowKept(AppSettings settings)
    {
        (settings.UnusedCoverDays <= 0 ? DeleteRightAwayOption : KeepOption).IsChecked = true;
        DaysBox.Text = (settings.UnusedCoverDays > 0 ? settings.UnusedCoverDays : 30).ToString(CultureInfo.InvariantCulture);
    }

    private Dictionary<GlobalAction, Hotkey?> ChosenShortcuts => _shortcutBoxes.ToDictionary(p => p.Key, p => p.Value.Hotkey);

    // One row per global shortcut: what it does, and the box with its keys.
    private void BuildShortcutRows()
    {
        foreach (var action in GlobalShortcuts.Actions)
        {
            var row = GlobalShortcutRows.RowDefinitions.Count;
            GlobalShortcutRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = GlobalShortcuts.Describe(action), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 12, 0) };
            var box = new ShortcutBox { Margin = new Thickness(0, 3, 0, 3) };
            System.Windows.Automation.AutomationProperties.SetName(box, $"Global shortcut: {GlobalShortcuts.Describe(action)}");
            box.HotkeyChanged += (_, _) => CheckShortcuts();
            Grid.SetRow(label, row);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            GlobalShortcutRows.Children.Add(label);
            GlobalShortcutRows.Children.Add(box);
            _shortcutBoxes[action] = box;
        }
    }

    // The same keys twice, or keys another program has: said under the rows.
    private string? CheckShortcuts()
    {
        var chosen = ChosenShortcuts;
        var problem = GlobalShortcuts.Problem(chosen);
        var taken = chosen.Where(c => c.Value is { } hotkey && GlobalHotkeys.Instance?.IsFree(hotkey) == false).ToList();
        foreach (var (action, box) in _shortcutBoxes)
        {
            box.IsTaken = taken.Any(t => t.Key == action);
        }

        var text = problem
                   ?? (taken.Count == 0 ? null
                       : $"{string.Join(", ", taken.Select(t => t.Value!.DisplayText))} {(taken.Count == 1 ? "is" : "are")} used by another program, so {(taken.Count == 1 ? "it" : "they")} won't work in Ambertune. Choose other keys.");
        GlobalShortcutProblem.Text = text ?? "";
        GlobalShortcutProblem.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        return problem;
    }

    private void OnDefaultShortcuts(object sender, RoutedEventArgs e)
    {
        foreach (var (action, box) in _shortcutBoxes)
        {
            box.Hotkey = GlobalShortcuts.Default(action);
        }

        CheckShortcuts();
    }

    private void ShowProblemSection()
    {
        VersionText.Text = $"Ambertune {ProblemReport.Version}" + (ProblemReport.LogFile is { } log ? $"  ·  log: {log}" : "");
        OpenLogButton.IsEnabled = ProblemReport.LogExists;
        OpenLogButton.ToolTip = ProblemReport.LogExists ? "Opens it in Notepad (or the app for .log files)" : "Nothing has been written to the log yet";
    }

    private void ShowProblemStatus(string text)
    {
        ProblemStatusText.Text = text;
        ProblemStatusText.Visibility = Visibility.Visible;
    }

    private void OnCopyProblemDetails(object sender, RoutedEventArgs e)
    {
        var details = ProblemReport.Details();
        try
        {
            Clipboard.SetText(details);
            var problems = ProblemReport.LatestProblems(ProblemReport.RecentProblems).Count;
            ShowProblemStatus(problems == 0
                ? "Copied. There are no warnings or errors in the log, so it's the versions only: say what happened in your own words too."
                : $"Copied, with the latest {(problems == 1 ? "warning or error" : $"{problems} warnings and errors")}. Paste it (Ctrl+V) into your report, and say what you were doing when it went wrong.");
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Log.Warn("Could not copy the problem details", ex);
            ShowProblemStatus("Couldn't copy: another app is using the clipboard. Try again in a moment.");
        }
    }

    private void ShowUpdates(AppSettings settings)
    {
        UpdatesOption.IsChecked = settings.CheckForUpdates;
        if (string.IsNullOrEmpty(UpdateStatusText.Text))
        {
            UpdateStatusText.Text = $"You have Ambertune {ProblemReport.Version}."
                + (settings.LastUpdateCheckUtc is { } last ? $" Last checked {last.ToLocalTime():d MMM yyyy, HH:mm}." : "");
        }
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        if (UpdateService.Instance is not { } updates)
        {
            return;
        }

        CheckUpdatesButton.IsEnabled = false;
        UpdateStatusText.Text = "Checking…";
        UpdateStatusText.Text = await updates.CheckNowAsync();
        CheckUpdatesButton.IsEnabled = true;
    }

    private void OnReportProblem(object sender, RoutedEventArgs e) =>
        OpenPage(ReportLinks.NewProblem(ProblemReport.Details()));

    private void OnSendFeedback(object sender, RoutedEventArgs e) => OpenPage(ReportLinks.Feedback);

    private void OnOpenSourceLicences(object sender, RoutedEventArgs e) => OpenSourceLicencesWindow.Show(this);

    /// <summary>Opens a page in the browser (a GitHub page: Report a problem, Send feedback).</summary>
    private void OpenPage(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open the browser", ex);
            ShowProblemStatus("Couldn't open the browser. Copy the problem details instead, and paste them into a report at " + ReportLinks.Repository + "/issues.");
        }
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (!ProblemReport.OpenLog())
        {
            ShowProblemStatus("Couldn't open the log. Show it in File Explorer instead.");
        }

        ShowProblemSection();
    }

    private void OnShowLogFolder(object sender, RoutedEventArgs e)
    {
        if (!ProblemReport.OpenLogFolder())
        {
            ShowProblemStatus("Couldn't open the log's folder.");
        }
    }

    private void ShowLastBackup()
    {
        LastBackupText.Text = _backup.LastBackupText;
        LastBackupText.ToolTip = _backup.LastBackupPath;
    }

    // ---- Your phone ----

    private sealed record PhoneRow(TrustedPhone Phone, string Name, string Line);

    private void ShowPhones()
    {
        var phones = PhoneLink.Instance?.Phones ?? [];
        PhonesList.ItemsSource = phones.Select(p => new PhoneRow(p, p.Name, PhoneLine(p))).ToList();
        NoPhonesText.Visibility = phones.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _ = ShowFirewallNoteAsync();
    }

    private PhoneReach _reach;

    /// <summary>Says so when Windows' firewall keeps phones from pairing with or reaching this PC.</summary>
    private async Task ShowFirewallNoteAsync()
    {
        _reach = await Ambertune.App.Services.FirewallCheck.CheckAsync();
        switch (_reach)
        {
            case PhoneReach.Blocked:
                FirewallNoteText.Text = "Pairing won't work: Windows' firewall blocks Ambertune, so phones can't reach this PC. " +
                    "In the firewall's list of allowed apps, choose Change settings and tick Private next to Ambertune, then pair again.";
                FirewallNoteButton.Content = "Open firewall settings";
                break;
            case PhoneReach.PublicNetwork:
                FirewallNoteText.Text = "Pairing won't work: this PC's network is set to Public in Windows, where phones can't reach Ambertune. " +
                    "On your home Wi-Fi, set it to Private in the network's properties.";
                FirewallNoteButton.Content = "Open network settings";
                break;
        }
        FirewallNoteButton.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, FirewallNoteButton.Content as string);
        FirewallNote.Visibility = _reach == PhoneReach.Fine ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnFirewallNoteButton(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_reach == PhoneReach.PublicNetwork)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true });
            }
            else
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("control.exe", "/name Microsoft.WindowsFirewall /page pageConfigureApps") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Ambertune.Core.Log.Warn("Opening the firewall or network settings failed.", ex);
        }
    }

    private static string PhoneLine(TrustedPhone phone)
    {
        var paired = "Paired " + phone.PairedUtc.ToLocalTime().ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
        return phone.LastSeenUtc is { } seen
            ? $"{paired} · last connected {seen.ToLocalTime().ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.CurrentCulture)}"
            : paired;
    }

    private void OnPairPhone(object sender, RoutedEventArgs e)
    {
        if (PhoneLink.Instance is { } link)
        {
            PairPhoneWindow.Show(this, link);
            ShowPhones();
        }
    }

    private void OnRemovePhone(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TrustedPhone phone } && PhoneLink.Instance is { } link)
        {
            link.Remove(phone);
            ShowPhones();
        }
    }

    private void OnBackup(object sender, RoutedEventArgs e)
    {
        _backup.ShowBackup(this);
        ShowLastBackup();
    }

    private void OnRestore(object sender, RoutedEventArgs e)
    {
        _backup.ShowRestore(this); // the settings stay as they are: backups don't have them
    }

    private AppTheme ChosenTheme =>
        LightThemeOption.IsChecked == true ? AppTheme.Light : SystemThemeOption.IsChecked == true ? AppTheme.System : AppTheme.Dark;

    // ---- Accent colour ----

    private const string CustomKey = "custom";
    private string _accentKey = AccentPalette.Gold;
    private System.Windows.Media.Color? _customColor;
    private bool _showingAccent;
    private bool _draggingHue;

    /// <summary>The accent chosen, as the setting keeps it ("" gold, "blue", "windows", "#RRGGBB").</summary>
    private string ChosenAccent => _accentKey == CustomKey
        ? _customColor is { } color ? AccentPalette.ToHex(color) : AccentPalette.Gold
        : _accentKey;

    private void ShowAccent(string? setting)
    {
        var value = AccentPalette.Normalize(setting);
        if (AccentPalette.IsCustom(value))
        {
            _customColor = AccentPalette.Base(value);
            _accentKey = CustomKey;
            SetHexText(_customColor.Value);
        }
        else
        {
            _accentKey = value;
        }

        RefreshAccentList();
        Theme.Changed -= OnThemeRepainted;
        Theme.Changed += OnThemeRepainted;
        Closed -= OnClosedStopRepaint;
        Closed += OnClosedStopRepaint;
        HueStrip.SizeChanged += (_, _) => PlaceHueThumb();
    }

    private void OnClosedStopRepaint(object? sender, EventArgs e) => Theme.Changed -= OnThemeRepainted;

    // The theme or accent changed (here, or Windows'): the swatches show the shades of the theme now showing.
    private void OnThemeRepainted(object? sender, EventArgs e) => RefreshAccentList();

    private void RefreshAccentList()
    {
        var dark = Theme.IsDark;
        var choices = AccentPalette.Presets
            .Select(p => new AccentChoice(p.Key, p.Name, p.Key == AccentPalette.Gold ? "Gold (Ambertune's own)" : p.Name, AccentPalette.Shown(p.Key, dark), null))
            .ToList();
        var windows = AccentPalette.WindowsAccent();
        choices.Add(new AccentChoice(AccentPalette.Windows, "Windows accent colour",
            windows is null ? "Windows' accent colour (it can't be read on this PC, so gold is used)" : "The accent colour of Windows (Settings › Personalization › Colors); changes with it",
            AccentPalette.Shown(AccentPalette.Windows, dark), "\uE771"));
        choices.Add(new AccentChoice(CustomKey, "Custom colour", "Any colour: drag along the colours, or type a colour code",
            _customColor is { } custom ? AccentPalette.Shown(AccentPalette.ToHex(custom), dark) : null, "\uE790"));

        _showingAccent = true;
        AccentList.ItemsSource = choices;
        AccentList.SelectedItem = choices.FirstOrDefault(c => c.Key == _accentKey) ?? choices[0];
        _showingAccent = false;
        CustomAccentPanel.Visibility = _accentKey == CustomKey ? Visibility.Visible : Visibility.Collapsed;
        PlaceHueThumb();

        // The theme tiles' dots: the accent in each theme.
        DarkThemeDot.Fill = Frozen(AccentPalette.Shown(ChosenAccent, dark: true));
        LightThemeDot.Fill = Frozen(AccentPalette.Shown(ChosenAccent, dark: false));
    }

    private static System.Windows.Media.SolidColorBrush Frozen(System.Windows.Media.Color color)
    {
        var brush = new System.Windows.Media.SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnAccentChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_showingAccent || AccentList.SelectedItem is not AccentChoice choice)
        {
            return;
        }

        _accentKey = choice.Key;
        if (choice.Key == CustomKey && _customColor is null)
        {
            // Custom starts from the colour showing now, to change from there.
            _customColor = AccentPalette.Base(Theme.Accent);
            SetHexText(_customColor.Value);
        }

        CustomAccentPanel.Visibility = _accentKey == CustomKey ? Visibility.Visible : Visibility.Collapsed;
        TryAccent();
    }

    // Shows the accent right away, so it can be tried before saving (Theme.Changed then repaints the swatches).
    private void TryAccent()
    {
        if (!IsInitialized)
        {
            return;
        }

        var before = Theme.Accent;
        Theme.SetAccent(ChosenAccent);
        if (before == Theme.Accent)
        {
            RefreshAccentList();
        }
    }

    private void SetHexText(System.Windows.Media.Color color)
    {
        _showingAccent = true;
        AccentHexBox.Text = AccentPalette.ToHex(color);
        _showingAccent = false;
    }

    private void OnAccentHexChanged(object sender, TextChangedEventArgs e)
    {
        if (_showingAccent || AccentHexBox.Text.Trim().TrimStart('#').Length != 6 || !AccentPalette.TryParse(AccentHexBox.Text, out var color))
        {
            return;
        }

        _customColor = color;
        _accentKey = CustomKey;
        TryAccent();
    }

    private void PlaceHueThumb()
    {
        if (_customColor is not { } color || HueStrip.ActualWidth <= HueThumb.Width)
        {
            return;
        }

        System.Windows.Controls.Canvas.SetLeft(HueThumb, AccentPalette.HueOf(color) / 360 * (HueStrip.ActualWidth - HueThumb.Width));
        HueThumb.Fill = Frozen(color);
    }

    private void SetCustomHue(double hue)
    {
        _customColor = AccentPalette.FromHue(hue);
        _accentKey = CustomKey;
        SetHexText(_customColor.Value);
        TryAccent();
        PlaceHueThumb();
    }

    private void PickHue(double x)
    {
        var width = HueStrip.ActualWidth - HueThumb.Width;
        if (width > 0)
        {
            SetCustomHue(Math.Clamp((x - HueThumb.Width / 2) / width, 0, 1) * 360);
        }
    }

    private void OnHueDown(object sender, MouseButtonEventArgs e)
    {
        HueStrip.Focus();
        _draggingHue = HueStrip.CaptureMouse();
        PickHue(e.GetPosition(HueStrip).X);
        e.Handled = true;
    }

    private void OnHueMove(object sender, MouseEventArgs e)
    {
        if (_draggingHue && e.LeftButton == MouseButtonState.Pressed)
        {
            PickHue(e.GetPosition(HueStrip).X);
        }
    }

    private void OnHueUp(object sender, MouseButtonEventArgs e)
    {
        _draggingHue = false;
        HueStrip.ReleaseMouseCapture();
    }

    // Left/Right move the hue a little (Shift: more).
    private void OnHueKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right))
        {
            return;
        }

        var step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 30 : 6;
        var hue = AccentPalette.HueOf(_customColor ?? AccentPalette.Base(Theme.Accent)) + (e.Key == Key.Right ? step : -step);
        SetCustomHue((hue + 360) % 360);
        e.Handled = true;
    }

    // Shows the theme right away, so it can be tried before saving.
    private void OnThemeChosen(object sender, RoutedEventArgs e)
    {
        if (IsInitialized)
        {
            Theme.Apply(ChosenTheme);
        }
    }

    private int? Days => int.TryParse(DaysBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is >= 1 and <= 3650
        ? days
        : null;

    private static string Size(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{Math.Max(1, bytes / 1024)} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB",
    };

    private async Task ShowStorageAsync(string? before)
    {
        try
        {
            var report = await _storage.MeasureAsync();
            var total = report.Files == 0
                ? "There are no cover pictures yet."
                : $"Cover pictures use {Size(report.Bytes)} ({report.Files} {(report.Files == 1 ? "picture" : "pictures")}).";
            var unused = report.UnusedFiles == 0
                ? report.Files == 0 ? "" : " All of them are in use."
                : $" {report.UnusedFiles} of them ({Size(report.UnusedBytes)}) {(report.UnusedFiles == 1 ? "isn't" : "aren't")} used by any song, album or artist in your library now.";
            StorageText.Text = (before is null ? "" : before + " ") + total + unused + Waiting(report);
            ClearButton.IsEnabled = report.UnusedFiles > 0 || report.GoneSongs + report.GoneAlbums > 0;
            ClearButton.Tag = report;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warn("Measuring the covers folder failed.", ex);
            StorageText.Text = $"Couldn't measure the covers folder: {ex.Message}";
        }
    }

    // " 3 songs and 1 album that left your library are waiting to be forgotten."
    internal static string Waiting(CoverStorageReport report)
    {
        var parts = Gone(report);
        return parts is null ? "" : $" {parts} that left your library {(report.GoneSongs + report.GoneAlbums == 1 ? "is" : "are")} waiting to be forgotten.";
    }

    // "3 songs and 1 liked album", or null when there are none.
    private static string? Gone(CoverStorageReport report)
    {
        var parts = new List<string>();
        if (report.GoneSongs > 0)
        {
            parts.Add($"{report.GoneSongs} {(report.GoneSongs == 1 ? "song" : "songs")}");
        }

        if (report.GoneAlbums > 0)
        {
            parts.Add($"{report.GoneAlbums} liked {(report.GoneAlbums == 1 ? "album" : "albums")}");
        }

        return parts.Count == 0 ? null : string.Join(" and ", parts);
    }

    private async void OnDeleteUnused(object sender, RoutedEventArgs e)
    {
        if (ClearButton.Tag is not CoverStorageReport report)
        {
            return;
        }

        var pictures = report.UnusedFiles == 0 ? null
            : $"deletes {report.UnusedFiles} {(report.UnusedFiles == 1 ? "picture" : "pictures")} ({Size(report.UnusedBytes)}) that no song, " +
              "album or artist in your library uses now, including pictures of albums and artists kept in case they come back";
        var gone = Gone(report) is { } what
            ? $"forgets everything kept about {what} that left your library (likes, sound settings, play history, playlist entries)"
            : null;
        var message = $"This {string.Join(", and ", new[] { pictures, gone }.OfType<string>())}. Your music files are not affected.";
        if (!DialogWindow.Confirm(this, "Delete unused now?", message, "Delete"))
        {
            return;
        }

        ClearButton.IsEnabled = false;
        try
        {
            var result = await _storage.DeleteUnusedNowAsync();
            var forgot = Gone(result) is { } forgotten ? $" Forgot {forgotten}." : "";
            var deleted = result.DeletedFiles == 0 && forgot.Length > 0 ? ""
                : $" Deleted {result.DeletedFiles} {(result.DeletedFiles == 1 ? "picture" : "pictures")} ({Size(result.DeletedBytes)}).";
            await ShowStorageAsync((deleted + forgot).Trim());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warn("Deleting unused covers failed.", ex);
            StorageText.Text = $"Couldn't delete the pictures: {ex.Message}";
        }
    }

    private void OnDaysFocused(object sender, KeyboardFocusChangedEventArgs e) => KeepOption.IsChecked = true;

    // What's wrong with the pattern, if anything.
    private void OnPatternChanged(object sender, TextChangedEventArgs e)
    {
        var error = FileNamePattern.Validate(PatternBox.Text);
        if (error is null && ErrorText.Tag is PatternBoxTag)
        {
            ErrorText.Visibility = Visibility.Collapsed; // the pattern Save refused is fixed
            ErrorText.Tag = null;
        }

        PatternPreview.Text = error ?? "";
        PatternPreview.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        DefaultPatternButton.IsEnabled = PatternBox.Text.Trim() != FileNamePattern.Default;
    }

    private void OnDefaultPattern(object sender, RoutedEventArgs e)
    {
        PatternBox.Text = FileNamePattern.Default;
        PatternBox.Focus();
        PatternBox.CaretIndex = PatternBox.Text.Length;
    }

    // Puts "{field}" where the cursor is (in place of selected text), with a space before it when it would touch a word.
    private void OnInsertField(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string field })
        {
            return;
        }

        var token = $"{{{field}}}";
        var start = PatternBox.SelectionStart;
        var before = PatternBox.Text[..start];
        if (before.Length > 0 && (char.IsLetterOrDigit(before[^1]) || before[^1] == '}'))
        {
            token = " " + token;
        }

        PatternBox.SelectedText = token;
        PatternBox.SelectionLength = 0;
        PatternBox.CaretIndex = start + token.Length;
        PatternBox.Focus();
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (FileNamePattern.Validate(PatternBox.Text) is { } patternError)
        {
            ErrorText.Text = patternError;
            ErrorText.Tag = PatternBoxTag;
            ErrorText.Visibility = Visibility.Visible;
            RenamingSection.IsChecked = true;
            PatternBox.Focus();
            return;
        }

        if (CheckShortcuts() is { } shortcutProblem)
        {
            ErrorText.Tag = null;
            ErrorText.Text = shortcutProblem;
            ErrorText.Visibility = Visibility.Visible;
            ShortcutsSection.IsChecked = true;
            return;
        }

        if (SilenceLevel.Parse(SilenceLevelBox.Text) is null && SkipSilenceOption.IsChecked == true)
        {
            ShowSilenceLevelError();
            return;
        }

        if (KeepOption.IsChecked == true && Days is null)
        {
            ErrorText.Tag = null;
            ErrorText.Text = "Enter how many days to keep the pictures (1 to 3650), or choose to delete them right away.";
            ErrorText.Visibility = Visibility.Visible;
            KeptSection.IsChecked = true;
            DaysBox.Focus();
            return;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>The speaker next to the silence level: a tone at that level, at the player's volume (as a song would be).</summary>
    // Closing to the notification area needs the icon there (to come back and to quit).
    private void OnTrayIconClicked(object sender, RoutedEventArgs e) => CloseToTrayOption.IsEnabled = TrayIconOption.IsChecked == true;

    private void OnCrossfadeChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ShowCrossfade();

    // The crossfade's length beside its slider; the album option only matters with a crossfade.
    private void ShowCrossfade()
    {
        if (CrossfadeText is null || CrossfadeKeepAlbumsOption is null)
        {
            return; // still loading
        }

        var seconds = (int)Math.Round(CrossfadeSlider.Value);
        CrossfadeText.Text = seconds == 0 ? "Off" : seconds == 1 ? "1 second" : $"{seconds} seconds";
        CrossfadeKeepAlbumsOption.IsEnabled = seconds > 0;
    }

    private void OnPlaySilenceLevel(object sender, RoutedEventArgs e)
    {
        if (SilenceLevel.Parse(SilenceLevelBox.Text) is not { } level)
        {
            ShowSilenceLevelError();
            return;
        }

        if (ErrorText.Tag as string == SilenceLevelTag)
        {
            ErrorText.Visibility = Visibility.Collapsed;
        }

        var follows = SilenceFollowsVolumeOption.IsChecked == true;
        var volume = _settings.IsMuted ? 0 : Math.Clamp(_settings.Volume, 0, 1);
        if (follows && volume <= 0)
        {
            ErrorText.Tag = SilenceLevelTag;
            ErrorText.Text = "Ambertune's volume is off (muted or at 0): turn it up in the player bar to hear the sound as it will play.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        // Not counting the volume: exactly as loud as the level, whatever the volume is (Windows is made up for).
        // Counting it: the loudest sound that's skipped, as it will play.
        var played = (float)(volume * volume); // the player's volume curve
        LevelPreview.Play(SilenceLevel.PreviewPeak(level, follows, played, WindowsVolume.TurnedDownDb()));
        ShowSilenceNow(); // Windows' volume may have changed since
    }

    // The line under the level: what it means at the volume right now. Turned far down, every level above some point
    // reaches the -15 dB ceiling and they all skip the same; it says so (the speaker sounds the same for them too).
    private void ShowSilenceNow()
    {
        if (SilenceLevel.Parse(SilenceLevelBox.Text) is not { } level)
        {
            SilenceNowText.Visibility = Visibility.Collapsed;
            return;
        }

        SilenceNowText.Visibility = Visibility.Visible;
        if (SilenceFollowsVolumeOption.IsChecked != true)
        {
            var reaches = SilenceLevel.PreviewReaches(level, WindowsVolume.TurnedDownDb());
            SilenceNowText.Text = reaches >= level
                ? $"The speaker button plays it at exactly {level} dB, however Ambertune's and Windows' volume are set."
                : $"Windows is turned down too far to play {level} dB: the speaker button plays it at {reaches} dB, its loudest. Turn Windows up to hear {level} dB.";
            return;
        }

        var volume = _settings.IsMuted ? 0 : Math.Clamp(_settings.Volume, 0, 1);
        if (volume <= 0)
        {
            SilenceNowText.Text = "Ambertune's volume is off now (muted or at 0), so the level counts as it is.";
            return;
        }

        var played = (float)(volume * volume); // the player's volume curve
        var windowsDb = WindowsVolume.TurnedDownDb();
        var windows = windowsDb > -0.5 ? "Windows at full" : $"Windows {Math.Round(windowsDb):0} dB";
        var now = $"At your volume now (Ambertune {Math.Round(volume * 100):0}%, {windows})";
        var sameAbove = SilenceLevel.SameAbove(played, windowsDb);
        SilenceNowText.Text = level > sameAbove
            ? $"{now}, every level above {sameAbove} skips the same: what's quieter than {SilenceLevel.VolumeCeiling} dB in the file " +
              $"(louder always plays, so songs aren't cut into). Choose {-sameAbove} or more, or turn the volume up, to hear a difference."
            : $"{now}: what's quieter than {SilenceLevel.Heard(level, played, 1f, windowsDb)} dB in the file is skipped.";
    }

    private void OnSilenceFollowsVolumeClicked(object sender, RoutedEventArgs e) => ShowSilenceNow();

    private void ShowSilenceLevelError()
    {
        ErrorText.Tag = SilenceLevelTag;
        ErrorText.Text = $"Enter how quiet counts as silence: a number from {-SilenceLevel.Highest} to {-SilenceLevel.Lowest} (it means -{-SilenceLevel.Highest} to -{-SilenceLevel.Lowest} dB; 60 at first).";
        ErrorText.Visibility = Visibility.Visible;
        PlaybackSection.IsChecked = true;
        SilenceLevelBox.Focus();
        SilenceLevelBox.SelectAll();
    }
}

/// <summary>A swatch of Settings' accent colours. A null colour shows the colours of the rainbow (custom, none picked yet).</summary>
public sealed class AccentChoice
{
    private static readonly System.Windows.Media.Color DarkGlyph = System.Windows.Media.Color.FromRgb(0x16, 0x13, 0x0C);

    public AccentChoice(string key, string name, string tip, System.Windows.Media.Color? color, string? glyph)
    {
        Key = key;
        Name = name;
        Tip = tip;
        Glyph = glyph;
        System.Windows.Media.Brush fill;
        var onDark = true;
        if (color is { } c)
        {
            fill = new System.Windows.Media.SolidColorBrush(c);
            onDark = AccentPalette.Contrast(c, DarkGlyph) >= AccentPalette.Contrast(c, System.Windows.Media.Colors.White);
        }
        else
        {
            fill = new System.Windows.Media.LinearGradientBrush(
                [
                    new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromRgb(0xF2, 0x5C, 0x5C), 0),
                    new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromRgb(0xF2, 0xC3, 0x5C), 0.33),
                    new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromRgb(0x5C, 0xF2, 0xC3), 0.66),
                    new System.Windows.Media.GradientStop(System.Windows.Media.Color.FromRgb(0xC3, 0x5C, 0xF2), 1),
                ], 45);
        }

        fill.Freeze();
        Brush = fill;
        GlyphBrush = onDark ? new System.Windows.Media.SolidColorBrush(DarkGlyph) : System.Windows.Media.Brushes.White;
        GlyphBrush.Freeze();
    }

    public string Key { get; }

    public string Name { get; }

    public string Tip { get; }

    public System.Windows.Media.Brush Brush { get; }

    public string? Glyph { get; }

    public System.Windows.Media.Brush GlyphBrush { get; }
}
