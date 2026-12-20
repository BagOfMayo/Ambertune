using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ambertune.App.Infrastructure;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Views;

/// <summary>What the user chose in the equalizer.</summary>
public enum EqualizerChoice
{
    Cancelled,

    /// <summary>Save as the settings for every song (a song's own settings, if it had them, go).</summary>
    ForEverySong,

    /// <summary>Save as the song's own settings.</summary>
    ForThisSong,

    /// <summary>The song plays with the settings for every song again.</summary>
    RemoveSongsOwn,
}

/// <summary>
/// What the equalizer panel edits: the <see cref="Equalizer"/> (the player's when <see cref="Live"/>: heard at once),
/// for every song or for <see cref="Song"/>, and what to do with the user's choice.
/// </summary>
public sealed record EqualizerRequest(Equalizer Equalizer, Track? Song, bool SongHasOwn, bool Live, Action<EqualizerChoice> Done);

/// <summary>
/// The equalizer and mono, as a panel that slides up at the bottom right of the main window: on/off, a preset, and ten
/// sliders, for every song or for one song. Every change goes straight to the <see cref="Equalizer"/> it's given; Save
/// keeps it; Cancel, its ✕, Esc or closing it any other way puts back what was there before.
/// </summary>
public partial class EqualizerPanel : UserControl
{
    private readonly List<(Slider Slider, TextBlock Value)> _bands = [];
    private EqualizerRequest? _request;
    private Equalizer _equalizer = new();
    private SoundSettings _was = new Equalizer().Settings;
    private bool _updating;

    public EqualizerPanel()
    {
        InitializeComponent();
        for (var band = 0; band < Equalizer.Frequencies.Count; band++)
        {
            AddBand(band);
        }
    }

    /// <summary>The panel is showing something to edit.</summary>
    public bool IsOpen => _request is not null;

    /// <summary>What it edits now (null: closed).</summary>
    public EqualizerRequest? Request => _request;

    /// <summary>Saved, cancelled or closed: the main window slides it away.</summary>
    public event EventHandler? Finished;

    /// <summary>Shows <paramref name="request"/>'s equalizer (an open one is cancelled first).</summary>
    public void Open(EqualizerRequest request)
    {
        Cancel();
        _request = request;
        _equalizer = request.Equalizer;
        _was = request.Equalizer.Settings;
        var song = request.Song;
        ScopeArea.Visibility = song is null ? Visibility.Collapsed : Visibility.Visible;
        RemoveOwnButton.Visibility = song is not null && request.SongHasOwn ? Visibility.Visible : Visibility.Collapsed;
        if (song is not null)
        {
            SongText.Text = $"{song.Title} — {song.Artist}";
            SongText.ToolTip = SongText.Text;
            (request.SongHasOwn ? ThisSongOption : EverySongOption).IsChecked = true;
            NotPlayingText.Visibility = request.Live ? Visibility.Collapsed : Visibility.Visible;
        }

        Show(_equalizer.Settings);
    }

    /// <summary>Gives the keyboard to the panel (Enter saves, Esc closes, arrows move a slider).</summary>
    public void FocusFirst() => (EnabledBox.IsEnabled ? EnabledBox : (UIElement)_bands[0].Slider).Focus();

    /// <summary>Closes it without saving: what was there before comes back.</summary>
    public void Cancel() => Close(EqualizerChoice.Cancelled);

    /// <summary>"32 Hz", "1 kHz", "16 kHz".</summary>
    public static string FrequencyText(int hertz) => hertz >= 1000 ? $"{hertz / 1000} kHz" : $"{hertz} Hz";

    /// <summary>"+3.5", "0", "−6" (dB).</summary>
    public static string GainText(double gain) => gain switch
    {
        > 0 => "+" + gain.ToString("0.#", CultureInfo.CurrentCulture),
        < 0 => "−" + (-gain).ToString("0.#", CultureInfo.CurrentCulture),
        _ => "0",
    };

    private void AddBand(int band)
    {
        var frequency = Equalizer.Frequencies[band];
        var value = new TextBlock
        {
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
            Height = 18,
        };
        value.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
        var slider = new Slider { Style = (Style)FindResource("BandSliderStyle"), HorizontalAlignment = HorizontalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(slider, FrequencyText(frequency));
        slider.ToolTip = $"{FrequencyText(frequency)} (double-click: back to 0)";
        slider.ValueChanged += (_, e) => OnBandChanged(band, e.NewValue);
        slider.MouseDoubleClick += (_, e) =>
        {
            slider.Value = 0;
            e.Handled = true;
        };
        var label = new TextBlock
        {
            Text = frequency >= 1000 ? $"{frequency / 1000}k" : frequency.ToString(CultureInfo.InvariantCulture),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var column = new StackPanel();
        column.Children.Add(value);
        column.Children.Add(slider);
        column.Children.Add(label);
        Bands.Children.Add(column);
        _bands.Add((slider, value));
    }

    // Puts the settings on screen (without counting it as the user's change).
    private void Show(SoundSettings settings)
    {
        _updating = true;
        try
        {
            EnabledBox.IsChecked = settings.EqualizerOn;
            MonoBox.IsChecked = settings.Mono;
            for (var i = 0; i < _bands.Count; i++)
            {
                _bands[i].Slider.Value = settings.Gain(i);
                _bands[i].Value.Text = GainText(settings.Gain(i));
            }

            PresetText.Text = EqualizerPresets.NameOf(_equalizer.Gains);
        }
        finally
        {
            _updating = false;
        }

        UpdateEnabledBox();
    }

    private void OnBandChanged(int band, double gain)
    {
        _bands[band].Value.Text = GainText(gain);
        if (_updating)
        {
            return;
        }

        _equalizer.SetGain(band, gain);
        PresetText.Text = EqualizerPresets.NameOf(_equalizer.Gains);
        if (gain != 0 && EnabledBox.IsChecked != true)
        {
            EnabledBox.IsChecked = true; // moving a slider turns the equalizer on
        }

        UpdateEnabledBox();
    }

    // A flat equalizer does nothing, so "Equalizer on" can't be ticked then (and is unticked).
    private void UpdateEnabledBox()
    {
        var flat = _equalizer.Gains.All(g => g == 0);
        EnabledBox.IsEnabled = !flat;
        if (flat && EnabledBox.IsChecked == true)
        {
            EnabledBox.IsChecked = false;
            _equalizer.Enabled = false;
        }
    }

    private void OnEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (!_updating)
        {
            _equalizer.Enabled = EnabledBox.IsChecked == true;
        }
    }

    private void OnMonoChanged(object sender, RoutedEventArgs e)
    {
        if (!_updating)
        {
            _equalizer.Mono = MonoBox.IsChecked == true;
        }
    }

    private void OnPresetClick(object sender, RoutedEventArgs e) => Menus.OpenBelow(PresetButton, items =>
    {
        var current = EqualizerPresets.NameOf(_equalizer.Gains);
        foreach (var (name, gains) in EqualizerPresets.All)
        {
            items.Add(Menus.Item(name, name == current ? "" : "", () => ChoosePreset(gains)));
        }
    });

    /// <summary>Applies a preset's gains (and turns the equalizer on, unless it's Flat). Mono stays as it is.</summary>
    internal void ChoosePreset(double[] gains)
    {
        _equalizer.SetGains(gains);
        if (gains.Any(g => g != 0))
        {
            _equalizer.Enabled = true;
        }

        Show(_equalizer.Settings);
    }

    private void OnReset(object sender, RoutedEventArgs e) => ChoosePreset(EqualizerPresets.All[0].Gains);

    private void OnSave(object sender, RoutedEventArgs e) => Close(ThisSongOption.IsChecked == true && ScopeArea.Visibility == Visibility.Visible
        ? EqualizerChoice.ForThisSong
        : EqualizerChoice.ForEverySong);

    private void OnCancel(object sender, RoutedEventArgs e) => Cancel();

    private void OnRemoveOwn(object sender, RoutedEventArgs e) => Close(EqualizerChoice.RemoveSongsOwn);

    private void Close(EqualizerChoice choice)
    {
        if (_request is not { } request)
        {
            return;
        }

        _request = null;
        if (choice is EqualizerChoice.Cancelled)
        {
            _equalizer.Apply(_was); // back to how it was
        }

        Finished?.Invoke(this, EventArgs.Empty);
        request.Done(choice);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // Enter saves even while a slider has the focus; Esc closes without saving.
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            OnSave(this, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            Cancel();
            e.Handled = true;
        }
    }
}
