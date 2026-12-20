using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Ambertune.Core.Profiles;

namespace Ambertune.App.Controls;

/// <summary>
/// A profile's round picture: its picture, or else its initial on its colour. A profile colour is drawn in the theme's
/// shade of it (ProfileBrush0-7, the first being the accent); any other colour as it is, with dark letters on light ones.
/// </summary>
public partial class ProfileAvatar : UserControl
{
    public static readonly DependencyProperty InitialProperty = DependencyProperty.Register(
        nameof(Initial), typeof(string), typeof(ProfileAvatar), new PropertyMetadata("", (d, e) => ((ProfileAvatar)d).InitialText.Text = (string)e.NewValue));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ProfileAvatar), new PropertyMetadata(null, (d, _) => ((ProfileAvatar)d).ShowFill()));

    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(
        nameof(Picture), typeof(ImageSource), typeof(ProfileAvatar), new PropertyMetadata(null, (d, _) => ((ProfileAvatar)d).ShowPicture()));

    private static readonly Brush DarkText = Frozen(Color.FromRgb(0x1A, 0x1A, 0x1E));

    public ProfileAvatar()
    {
        InitializeComponent();
        ShowFill();
    }

    public string Initial
    {
        get => (string)GetValue(InitialProperty);
        set => SetValue(InitialProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public ImageSource? Picture
    {
        get => (ImageSource?)GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    private void ShowFill()
    {
        // One of the profile colours: the theme's own shade of it (ProfileBrush0 is the accent), so it matches the app.
        if (Fill is SolidColorBrush { Color: var color } && ProfileStore.IndexOfColor($"#{color.R:X2}{color.G:X2}{color.B:X2}") is var index and >= 0)
        {
            Circle.SetResourceReference(Shape.FillProperty, $"ProfileBrush{index}");
            InitialText.SetResourceReference(TextBlock.ForegroundProperty, "OnProfileBrush");
            return;
        }

        Circle.Fill = Fill ?? Brushes.Gray;
        InitialText.Foreground = Fill is SolidColorBrush { Color: var c } && Luminance(c) > 0.55 ? DarkText : Brushes.White;
    }

    private void ShowPicture()
    {
        PictureBrush.ImageSource = Picture;
        PictureCircle.Visibility = Picture is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // Perceived brightness, 0 (black) to 1 (white).
    private static double Luminance(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
