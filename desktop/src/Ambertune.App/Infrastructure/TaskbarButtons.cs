using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;
using Ambertune.App.ViewModels;
using Ambertune.Core.Playback;

namespace Ambertune.App.Infrastructure;

/// <summary>Previous, play/pause and next buttons in the window's taskbar thumbnail (hover Ambertune in the taskbar).</summary>
internal static class TaskbarButtons
{
    private const char PreviousGlyph = (char)0xE892;
    private const char PlayGlyph = (char)0xE768;
    private const char PauseGlyph = (char)0xE769;
    private const char NextGlyph = (char)0xE893;

    public static void Attach(Window window, NowPlayingViewModel nowPlaying)
    {
        // The taskbar is dark unless Windows' mode (Settings › Personalization › Colors) is light.
        var color = WindowsUsesLightTaskbar() ? Color.FromRgb(0x1F, 0x1F, 0x1F) : Colors.White;
        var play = Glyph(PlayGlyph, color);
        var pause = Glyph(PauseGlyph, color);
        var playPause = new ThumbButtonInfo { Command = nowPlaying.PlayPauseCommand };
        var info = new TaskbarItemInfo();
        info.ThumbButtonInfos.Add(new ThumbButtonInfo { Command = nowPlaying.PreviousCommand, Description = "Previous", ImageSource = Glyph(PreviousGlyph, color) });
        info.ThumbButtonInfos.Add(playPause);
        info.ThumbButtonInfos.Add(new ThumbButtonInfo { Command = nowPlaying.NextCommand, Description = "Next", ImageSource = Glyph(NextGlyph, color) });

        void Update()
        {
            var playing = nowPlaying.Player.IsPlaying;
            playPause.ImageSource = playing ? pause : play;
            playPause.Description = playing ? "Pause" : "Play";
        }

        PropertyChangedEventHandler onChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerService.IsPlaying))
            {
                Update();
            }
        };
        nowPlaying.Player.PropertyChanged += onChanged;
        window.Closed += (_, _) => nowPlaying.Player.PropertyChanged -= onChanged;
        Update();
        window.TaskbarItemInfo = info;
    }

    private static bool WindowsUsesLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return false;
        }
    }

    // A Segoe MDL2 icon as a 16 x 16 image.
    private static ImageSource Glyph(char glyph, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var typeface = new Typeface(new FontFamily("Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(glyph.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 14, brush, 1.0);
        var geometry = text.BuildGeometry(new Point(0, 0));
        var bounds = geometry.Bounds;
        geometry.Transform = new TranslateTransform(8 - (bounds.Left + bounds.Width / 2), 8 - (bounds.Top + bounds.Height / 2));
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        drawing.Children.Add(new GeometryDrawing(brush, null, geometry));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }
}
