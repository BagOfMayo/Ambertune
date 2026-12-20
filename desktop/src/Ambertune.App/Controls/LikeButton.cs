using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Ambertune.App.Services;

namespace Ambertune.App.Controls;

/// <summary>Where a song's heart is, for the settings that hide them: anywhere else (albums, playlists, a song's page) it always shows.</summary>
public enum LikePlace
{
    Always,

    /// <summary>In a song list's rows (song lists, playlists, the queue, the big cover's songs).</summary>
    List,

    /// <summary>The playing song's heart (the player bar, the big cover).</summary>
    PlayerBar,
}

/// <summary>
/// Heart button: an outline heart, filled in the accent colour once liked. Bind <see cref="Item"/> to what it likes (a
/// song, playlist entry, queue item or playlist) and <see cref="IsLiked"/> to that item's state; a click toggles it.
/// The tooltip and screen-reader name follow the state.
/// </summary>
public class LikeButton : Button
{
    public static readonly DependencyProperty IsLikedProperty = DependencyProperty.Register(
        nameof(IsLiked), typeof(bool), typeof(LikeButton), new PropertyMetadata(false, (d, _) => ((LikeButton)d).UpdateText()));

    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(object), typeof(LikeButton), new PropertyMetadata(null));

    /// <summary>What the button says while not liked, e.g. "Like playlist".</summary>
    public static readonly DependencyProperty LikeTextProperty = DependencyProperty.Register(
        nameof(LikeText), typeof(string), typeof(LikeButton), new PropertyMetadata("Like", (d, _) => ((LikeButton)d).UpdateText()));

    public static readonly DependencyProperty UnlikeTextProperty = DependencyProperty.Register(
        nameof(UnlikeText), typeof(string), typeof(LikeButton),
        new PropertyMetadata("Remove from Liked", (d, _) => ((LikeButton)d).UpdateText()));

    public static readonly DependencyProperty PlaceProperty = DependencyProperty.Register(
        nameof(Place), typeof(LikePlace), typeof(LikeButton), new PropertyMetadata(LikePlace.Always, (d, _) => ((LikeButton)d).UpdateShown()));

    private static readonly HashSet<LikePlace> Off = [];

    /// <summary>A place was switched on or off.</summary>
    public static event EventHandler? IsOnChanged;

    public LikeButton()
    {
        UpdateText();
        Loaded += (_, _) =>
        {
            IsOnChanged -= OnPlacesChanged;
            IsOnChanged += OnPlacesChanged;
            UpdateShown();
        };
        Unloaded += (_, _) => IsOnChanged -= OnPlacesChanged;
    }

    /// <summary>Where this heart is (Settings › Appearance can hide the hearts in song lists and in the player bar).</summary>
    public LikePlace Place
    {
        get => (LikePlace)GetValue(PlaceProperty);
        set => SetValue(PlaceProperty, value);
    }

    public static bool IsOn(LikePlace place) => !Off.Contains(place);

    public static void SetOn(LikePlace place, bool on)
    {
        if (place != LikePlace.Always && (on ? Off.Remove(place) : Off.Add(place)))
        {
            IsOnChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Takes each place's switch from the settings.</summary>
    public static void Apply(Core.Settings.AppSettings settings)
    {
        SetOn(LikePlace.List, settings.ShowLikesInLists);
        SetOn(LikePlace.PlayerBar, settings.ShowLikesInPlayerBar);
    }

    private void OnPlacesChanged(object? sender, EventArgs e) => UpdateShown();

    private void UpdateShown()
    {
        if (IsOn(Place))
        {
            ClearValue(VisibilityProperty);
        }
        else
        {
            Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Handles the clicks; set once at startup.</summary>
    public static LikeActions? Actions { get; set; }

    public bool IsLiked
    {
        get => (bool)GetValue(IsLikedProperty);
        set => SetValue(IsLikedProperty, value);
    }

    public object? Item
    {
        get => GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    public string LikeText
    {
        get => (string)GetValue(LikeTextProperty);
        set => SetValue(LikeTextProperty, value);
    }

    public string UnlikeText
    {
        get => (string)GetValue(UnlikeTextProperty);
        set => SetValue(UnlikeTextProperty, value);
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (Item is { } item)
        {
            Actions?.Toggle(item);
        }
    }

    private void UpdateText()
    {
        var text = IsLiked ? UnlikeText : LikeText;
        ToolTip = text;
        AutomationProperties.SetName(this, text);
    }
}
