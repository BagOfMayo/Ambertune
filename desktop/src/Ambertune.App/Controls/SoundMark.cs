using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Ambertune.App.Services;
using Ambertune.Core.Models;

namespace Ambertune.App.Controls;

/// <summary>
/// The equalizer mark by a song's heart: shown (in the accent colour) only for a song with its own sound settings.
/// A click opens the equalizer for that song; the tooltip says what the settings are. Bind <see cref="Track"/>.
/// </summary>
public class SoundMark : Button
{
    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Track), typeof(SoundMark), new PropertyMetadata(null));

    public SoundMark()
    {
        ToolTip = "";
        AutomationProperties.SetName(this, "This song's own sound settings");
        ToolTipOpening += (_, _) => ToolTip = Track is { } track && Actions is { } actions
            ? $"This song's own sound settings: {actions.Describe(track)} (click to change them)"
            : "This song's own sound settings";
    }

    /// <summary>Handles the clicks; set once at startup.</summary>
    public static EqualizerActions? Actions { get; set; }

    public Track? Track
    {
        get => (Track?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (Track is { } track)
        {
            Actions?.Edit(track);
        }
    }
}
