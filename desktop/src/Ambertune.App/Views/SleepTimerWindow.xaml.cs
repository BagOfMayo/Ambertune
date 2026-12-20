using System.Globalization;
using System.Windows;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Playback;

namespace Ambertune.App.Views;

/// <summary>
/// The sleep timer's "Set a time…": pause after hours and minutes, or at a time of day. Remembers what was typed until
/// Ambertune closes.
/// </summary>
public partial class SleepTimerWindow : Window
{
    private static bool _lastWasAt;
    private static string _lastHours = "0";
    private static string _lastMinutes = "20";
    private static string? _lastTime;

    private readonly Func<DateTime> _now;

    private SleepTimerWindow(Window? owner, Func<DateTime>? now)
    {
        InitializeComponent();
        _now = now ?? (() => DateTime.Now);
        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        HoursBox.Text = _lastHours;
        MinutesBox.Text = _lastMinutes;
        TimeBox.Text = _lastTime ?? FormatTime(NextHalfHour(_now().AddHours(1)));
        (_lastWasAt ? AtOption : AfterOption).IsChecked = true;
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        Loaded += (_, _) =>
        {
            var box = _lastWasAt ? TimeBox : MinutesBox;
            box.Focus();
            box.SelectAll();
        };
        Update();
    }

    /// <summary>The length chosen (worked out from the time of day for "Pause at"), or null if cancelled.</summary>
    public TimeSpan? Length { get; private set; }

    /// <summary>Asks when the music should pause; returns how long from now, or null if cancelled.</summary>
    public static TimeSpan? Ask(Window? owner, Func<DateTime>? now = null)
    {
        var dialog = new SleepTimerWindow(owner, now);
        return dialog.ShowDialog() == true ? dialog.Length : null;
    }

    private bool IsAt => AtOption.IsChecked == true;

    // The length the fields describe right now (null: not a valid time), and the line under them.
    private TimeSpan? Update()
    {
        if (Preview is null)
        {
            return null; // still loading
        }

        var now = _now();
        TimeSpan? length;
        string problem;
        if (IsAt)
        {
            length = SleepTimes.ParseTimeOfDay(TimeBox.Text) is { } time ? SleepTimes.Until(time, now) : null;
            problem = "Type a time of day, for example 23:30 or 11:30 pm.";
        }
        else
        {
            length = SleepTimes.ParseLength(HoursBox.Text, MinutesBox.Text);
            problem = "Type hours and minutes, from 1 minute up to 23 hours 59 minutes.";
        }

        if (length is { } ok)
        {
            var at = now + ok;
            var day = at.Date == now.Date ? "" : " tomorrow";
            Preview.Text = $"The music pauses at {FormatTime(at)}{day}, in {NowPlayingViewModel.DescribeLength(ok)}.";
            Preview.Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
        }
        else
        {
            Preview.Text = problem;
            Preview.Foreground = (System.Windows.Media.Brush)FindResource("ErrorBrush");
        }

        StartButton.IsEnabled = length is not null;
        return length;
    }

    private static string FormatTime(DateTime time) => time.ToString("t", CultureInfo.CurrentCulture);

    private static DateTime NextHalfHour(DateTime time)
    {
        var start = time.Date.AddHours(time.Hour);
        return time.Minute == 0 && time.Second == 0 ? time : time.Minute < 30 ? start.AddMinutes(30) : start.AddHours(1);
    }

    private void OnChanged(object sender, RoutedEventArgs e) => Update();

    private void OnAfterFieldFocused(object sender, RoutedEventArgs e) => AfterOption.IsChecked = true;

    private void OnAtFieldFocused(object sender, RoutedEventArgs e) => AtOption.IsChecked = true;

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (Update() is not { } length)
        {
            return;
        }

        _lastWasAt = IsAt;
        _lastHours = HoursBox.Text;
        _lastMinutes = MinutesBox.Text;
        _lastTime = TimeBox.Text;
        Length = length;
        DialogResult = true;
    }
}
