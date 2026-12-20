using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using Ambertune.App.Services;

namespace Ambertune.App.Controls;

/// <summary>
/// Shows a cover by cover id. The image is decoded at display size on a background thread;
/// until then (or when there is no cover) a music-note placeholder is shown.
/// </summary>
public class CoverArt : Control
{
    public static readonly DependencyProperty CoverIdProperty = DependencyProperty.Register(
        nameof(CoverId), typeof(string), typeof(CoverArt), new PropertyMetadata(null, OnSourceChanged));

    /// <summary>Displayed size in device-independent pixels; the image is decoded at this size times the DPI scale.</summary>
    public static readonly DependencyProperty DecodeSizeProperty = DependencyProperty.Register(
        nameof(DecodeSize), typeof(double), typeof(CoverArt), new PropertyMetadata(64d, OnSourceChanged));

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(CoverArt), new PropertyMetadata(new CornerRadius(4)));

    /// <summary>Short text shown on the placeholder (e.g. "Drop a picture here" where a cover can be dropped).</summary>
    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(CoverArt), new PropertyMetadata(null));

    private static readonly DependencyPropertyKey ImageSourcePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(ImageSource), typeof(ImageSource), typeof(CoverArt), new PropertyMetadata(null));

    public static readonly DependencyProperty ImageSourceProperty = ImageSourcePropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasImagePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasImage), typeof(bool), typeof(CoverArt), new PropertyMetadata(false));

    public static readonly DependencyProperty HasImageProperty = HasImagePropertyKey.DependencyProperty;

    private int _loadVersion;

    public string? CoverId
    {
        get => (string?)GetValue(CoverIdProperty);
        set => SetValue(CoverIdProperty, value);
    }

    public double DecodeSize
    {
        get => (double)GetValue(DecodeSizeProperty);
        set => SetValue(DecodeSizeProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public string? Hint
    {
        get => (string?)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public ImageSource? ImageSource => (ImageSource?)GetValue(ImageSourceProperty);

    public bool HasImage => (bool)GetValue(HasImageProperty);

    protected override AutomationPeer OnCreateAutomationPeer() => new CoverArtAutomationPeer(this);

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((CoverArt)d).Reload();

    private async void Reload()
    {
        var version = ++_loadVersion;
        var coverId = CoverId;
        if (string.IsNullOrEmpty(coverId))
        {
            SetImage(null);
            return;
        }

        var pixels = (int)Math.Ceiling(DecodeSize * VisualTreeHelper.GetDpi(this).DpiScaleX);
        if (CoverImageCache.TryGet(coverId, pixels, out var cached))
        {
            SetImage(cached);
            return;
        }

        SetImage(null);
        var image = await CoverImageCache.LoadAsync(coverId, pixels);

        // Rows get recycled while scrolling; ignore results for a cover we no longer show.
        if (version == _loadVersion)
        {
            SetImage(image);
        }
    }

    private void SetImage(ImageSource? image)
    {
        SetValue(ImageSourcePropertyKey, image);
        SetValue(HasImagePropertyKey, image is not null);
    }

    /// <summary>
    /// Covers given a name (the now-playing cover, an album page's cover) are reported to screen readers as images;
    /// the small ones in every list row are decoration and stay out of the way.
    /// </summary>
    private sealed class CoverArtAutomationPeer(CoverArt owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(CoverArt);

        protected override bool IsControlElementCore() => !string.IsNullOrEmpty(AutomationProperties.GetName(Owner));

        protected override bool IsContentElementCore() => IsControlElementCore();

        protected override List<AutomationPeer>? GetChildrenCore() => null; // the placeholder's glyph and hint are visual only
    }
}
