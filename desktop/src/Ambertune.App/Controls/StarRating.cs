using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ambertune.App.Services;
using Ambertune.Core.Models;

namespace Ambertune.App.Controls;

/// <summary>Where stars show; each place can be switched off in Settings › Appearance.</summary>
public enum StarPlace
{
    /// <summary>Song lists: left of the heart.</summary>
    List,

    /// <summary>The player bar: right of the song playing's heart.</summary>
    PlayerBar,
}

/// <summary>
/// Five stars for a song's rating (saved in its file, see Core.Library.SongRating). Hovering shows what a click would
/// give; a click on a star rates the song that many stars, a click on the star it already has clears the rating.
/// Hidden where its <see cref="Place"/> is switched off.
/// </summary>
public class StarRating : StackPanel
{
    public const string FullStar = "";
    public const string EmptyStar = "";

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Track), typeof(StarRating), new PropertyMetadata(null, (d, e) => ((StarRating)d).OnTrackChanged(e)));

    public static readonly DependencyProperty PlaceProperty = DependencyProperty.Register(
        nameof(Place), typeof(StarPlace), typeof(StarRating), new PropertyMetadata(StarPlace.List, (d, _) => ((StarRating)d).Update()));

    public static readonly DependencyProperty StarSizeProperty = DependencyProperty.Register(
        nameof(StarSize), typeof(double), typeof(StarRating), new PropertyMetadata(15.0, (d, _) => ((StarRating)d).Update())); // as big as the heart

    /// <summary>The heart column of song lists without stars.</summary>
    public const double HeartColumnWidth = 76;

    /// <summary>What the stars add to a heart column (five 15 px stars with their padding, and the gap before the heart).</summary>
    public const double ListStarsWidth = 88;

    private static readonly HashSet<StarPlace> Off = [];
    private readonly TextBlock[] _stars = new TextBlock[5];
    private int _hover;

    public StarRating()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Background = Brushes.Transparent; // the gaps between stars take the mouse too
        Cursor = Cursors.Hand;
        ToolTip = "Rate this song (click the same star again to clear it)";
        for (var i = 0; i < 5; i++)
        {
            var star = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(1, 0, 1, 0) };
            star.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            _stars[i] = star;
            Children.Add(star);
        }

        Loaded += (_, _) =>
        {
            IsOnChanged -= OnPlacesChanged;
            IsOnChanged += OnPlacesChanged;
            Update();
        };
        Unloaded += (_, _) => IsOnChanged -= OnPlacesChanged;
        Update();
    }

    /// <summary>Saves ratings; set once at startup.</summary>
    public static RatingActions? Actions { get; set; }

    /// <summary>
    /// Marks a song list's heart column with its width without stars (a DataGrid column, or a ColumnDefinition of the
    /// queue's and playlists' rows and their headers): it's <see cref="ListStarsWidth"/> wider while list stars are on.
    /// Set from here, not bound: a DataGrid writes its columns' widths itself and would drop a binding.
    /// </summary>
    public static readonly DependencyProperty HeartColumnProperty = DependencyProperty.RegisterAttached(
        "HeartColumn", typeof(double), typeof(StarRating), new PropertyMetadata(0.0, OnHeartColumnChanged));

    private static readonly List<WeakReference<DependencyObject>> HeartColumns = [];

    public static double GetHeartColumn(DependencyObject column) => (double)column.GetValue(HeartColumnProperty);

    public static void SetHeartColumn(DependencyObject column, double value) => column.SetValue(HeartColumnProperty, value);

    /// <summary>What the stars add to heart columns now.</summary>
    public static double StarsWidthNow => IsOn(StarPlace.List) ? ListStarsWidth : 0;

    private static void OnHeartColumnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is double width and > 0)
        {
            HeartColumns.RemoveAll(w => !w.TryGetTarget(out _));
            HeartColumns.Add(new WeakReference<DependencyObject>(d));
            Size(d);
        }
    }

    private static void Size(DependencyObject column)
    {
        var width = GetHeartColumn(column) + StarsWidthNow;
        switch (column)
        {
            case DataGridColumn c:
                c.Width = new DataGridLength(width);
                break;
            case ColumnDefinition c:
                c.Width = new GridLength(width);
                break;
        }
    }

    private static void SizeHeartColumns()
    {
        HeartColumns.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var weak in HeartColumns.ToList())
        {
            if (weak.TryGetTarget(out var column))
            {
                Size(column);
            }
        }
    }

    /// <summary>A place was switched on or off.</summary>
    public static event EventHandler? IsOnChanged;

    public Track? Track
    {
        get => (Track?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public StarPlace Place
    {
        get => (StarPlace)GetValue(PlaceProperty);
        set => SetValue(PlaceProperty, value);
    }

    public double StarSize
    {
        get => (double)GetValue(StarSizeProperty);
        set => SetValue(StarSizeProperty, value);
    }

    /// <summary>The stars a star at <paramref name="x"/> (from the left) stands for: 1 to 5.</summary>
    public int StarAt(double x) => ActualWidth <= 0 ? 0 : Math.Clamp((int)(x / (ActualWidth / 5)) + 1, 1, 5);

    public static bool IsOn(StarPlace place) => !Off.Contains(place);

    public static void SetOn(StarPlace place, bool on)
    {
        if (on ? Off.Remove(place) : Off.Add(place))
        {
            SizeHeartColumns();
            IsOnChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>Takes each place's switch from the settings.</summary>
    public static void Apply(Core.Settings.AppSettings settings)
    {
        SetOn(StarPlace.List, settings.ShowStarsInLists);
        SetOn(StarPlace.PlayerBar, settings.ShowStarsInPlayerBar);
    }

    /// <summary>As if star <paramref name="stars"/> (1 to 5) was clicked.</summary>
    public void Rate(int stars)
    {
        if (Track is { } track)
        {
            Actions?.Rate(track, stars);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHover(StarAt(e.GetPosition(this).X));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(0);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true; // a click on the stars rates; it doesn't also start a drag or open the song
        Rate(StarAt(e.GetPosition(this).X));
        SetHover(0);
    }

    private void SetHover(int stars)
    {
        if (_hover != stars)
        {
            _hover = stars;
            Update();
        }
    }

    private void OnTrackChanged(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is Track old)
        {
            PropertyChangedEventManager.RemoveHandler(old, OnRatingChanged, nameof(Core.Models.Track.Rating));
        }

        if (e.NewValue is Track track)
        {
            PropertyChangedEventManager.AddHandler(track, OnRatingChanged, nameof(Core.Models.Track.Rating));
        }

        _hover = 0;
        Update();
    }

    private void OnRatingChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void OnPlacesChanged(object? sender, EventArgs e) => Update();

    private void Update()
    {
        Visibility = Track is not null && IsOn(Place) ? Visibility.Visible : Visibility.Collapsed;
        var rating = Track?.Rating ?? 0;
        var shown = _hover > 0 ? _hover : rating;
        for (var i = 0; i < 5; i++)
        {
            var star = _stars[i];
            star.FontSize = StarSize;
            star.Text = i < shown ? FullStar : EmptyStar;
            star.SetResourceReference(TextBlock.ForegroundProperty, i < shown ? "AccentBrush" : "TextMutedBrush");
        }

        AutomationProperties.SetName(this, rating == 0 ? "Not rated" : rating == 1 ? "Rated 1 star" : $"Rated {rating} stars");
    }
}
