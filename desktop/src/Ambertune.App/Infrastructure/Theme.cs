using System.IO;
using System.Security;
using System.Windows;
using Microsoft.Win32;
using Ambertune.Core;
using Ambertune.Core.Settings;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// The app's colors: dark, light, or the same as Windows' app mode. Every color in the UI is a DynamicResource from
/// Themes/Dark.xaml or Themes/Light.xaml (merged first in App.xaml), so switching replaces that one dictionary and
/// every window repaints at once, title bars included. Use from the UI thread.
/// </summary>
internal static class Theme
{
    private static readonly Uri DarkSource = new("pack://application:,,,/Ambertune;component/Themes/Dark.xaml");
    private static readonly Uri LightSource = new("pack://application:,,,/Ambertune;component/Themes/Light.xaml");
    private static bool _followingWindows;
    private static System.Windows.Media.Color? _windowsAccent;

    /// <summary>What the user chose.</summary>
    public static AppTheme Mode { get; private set; } = AppTheme.Dark;

    /// <summary>The colors switched between dark and light.</summary>
    public static event EventHandler? Changed;

    /// <summary>Whether the dark colors are showing (for "Same as Windows", whatever Windows uses now).</summary>
    public static bool IsDark { get; private set; } = true;

    /// <summary>The accent colour chosen (<see cref="AccentPalette"/>: "" is gold).</summary>
    public static string Accent { get; private set; } = AccentPalette.Gold;

    /// <summary>The theme and the accent colour (Settings › Appearance) together.</summary>
    public static void Apply(AppTheme mode, string? accent)
    {
        Accent = AccentPalette.Normalize(accent);
        _windowsAccent = AccentPalette.WindowsAccent();
        Mode = mode;
        UpdateFollowing();
        Show(WantsDark(mode), force: true);
    }

    /// <summary>Shows another accent colour (gold for "" or anything unknown); every window repaints.</summary>
    public static void SetAccent(string? accent)
    {
        var value = AccentPalette.Normalize(accent);
        if (value == Accent && value != AccentPalette.Windows)
        {
            return;
        }

        Accent = value;
        _windowsAccent = AccentPalette.WindowsAccent();
        UpdateFollowing();
        Show(IsDark, force: true);
    }

    /// <summary>Shows the colors for <paramref name="mode"/>; for <see cref="AppTheme.System"/> they follow Windows from now on.</summary>
    public static void Apply(AppTheme mode)
    {
        Mode = mode;
        UpdateFollowing();
        Show(WantsDark(mode));
    }

    private static bool WantsDark(AppTheme mode) => mode switch
    {
        AppTheme.Light => false,
        AppTheme.System => !WindowsUsesLightApps(),
        _ => true,
    };

    // Windows' settings are followed for "Same as Windows" and for Windows' accent colour.
    private static void UpdateFollowing()
    {
        var follow = Mode == AppTheme.System || Accent == AccentPalette.Windows;
        if (follow && !_followingWindows)
        {
            SystemEvents.UserPreferenceChanged += OnWindowsSettingChanged;
            _followingWindows = true;
        }
        else if (!follow && _followingWindows)
        {
            SystemEvents.UserPreferenceChanged -= OnWindowsSettingChanged;
            _followingWindows = false;
        }
    }

    /// <summary>Windows' "Choose your default app mode" (Settings › Personalization › Colors); light when unknown, as in Windows.</summary>
    public static bool WindowsUsesLightApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    /// <summary>Gives a window the title bar of the current theme (call when its handle exists: SourceInitialized).</summary>
    public static void ApplyTitleBar(Window window) => WindowHelpers.SetDarkTitleBar(window, IsDark, repaint: false);

    /// <summary>Stops following Windows (at exit: SystemEvents holds on to its handlers).</summary>
    public static void Stop()
    {
        if (_followingWindows)
        {
            SystemEvents.UserPreferenceChanged -= OnWindowsSettingChanged;
            _followingWindows = false;
        }
    }

    private static void Show(bool dark, bool force = false)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var index = IndexOfTheme(dictionaries);
        var wanted = dark ? DarkSource : LightSource;
        if (!force && index >= 0 && IsDark == dark && SameTheme(dictionaries[index].Source, dark))
        {
            return; // already showing
        }

        var colors = new ResourceDictionary { Source = wanted };
        var accentChanged = force;
        if (AccentPalette.For(Accent, dark) is { } accent)
        {
            // The chosen accent over the theme's gold: a fresh dictionary each time, so gold comes back by loading it again.
            colors["AccentBrush"] = Frozen(accent.Accent);
            colors["AccentHoverBrush"] = Frozen(accent.Hover);
            colors["AccentPressedBrush"] = Frozen(accent.Pressed);
            colors["OnAccentBrush"] = Frozen(accent.OnAccent);
            colors["RowSelectedBrush"] = Frozen(accent.RowSelected);
            colors["RowSelectedHoverBrush"] = Frozen(accent.RowSelectedHover);
            colors["ProfileBrush0"] = Frozen(accent.Accent); // the first profile colour is the accent (the default for a new profile)
        }
        if (index >= 0)
        {
            dictionaries[index] = colors;
        }
        else
        {
            dictionaries.Insert(0, colors);
        }

        var changed = IsDark != dark;
        IsDark = dark;
        if (changed)
        {
            Log.Info($"Theme: {(dark ? "dark" : "light")} ({Mode}).");
            foreach (Window window in app.Windows)
            {
                WindowHelpers.SetDarkTitleBar(window, dark, repaint: true);
            }

            Changed?.Invoke(null, EventArgs.Empty);
        }
        else if (accentChanged)
        {
            Changed?.Invoke(null, EventArgs.Empty); // the accent: what reads it once (the waveform) repaints
        }
    }

    private static System.Windows.Media.SolidColorBrush Frozen(System.Windows.Media.Color color)
    {
        var brush = new System.Windows.Media.SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static int IndexOfTheme(IList<ResourceDictionary> dictionaries)
    {
        for (var i = 0; i < dictionaries.Count; i++)
        {
            var source = dictionaries[i].Source?.OriginalString ?? "";
            if (source.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase)
                || source.EndsWith("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool SameTheme(Uri? source, bool dark) =>
        source?.OriginalString.EndsWith(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", StringComparison.OrdinalIgnoreCase) == true;

    // Windows' app mode changed (or another user preference: the check is cheap).
    private static void OnWindowsSettingChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (Mode == AppTheme.System)
                {
                    Show(!WindowsUsesLightApps());
                }

                if (Accent == AccentPalette.Windows && AccentPalette.WindowsAccent() is var now && now != _windowsAccent)
                {
                    _windowsAccent = now;
                    Show(IsDark, force: true); // Windows' accent colour changed
                }
            });
        }
    }
}
