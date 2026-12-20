using System.Windows;
using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;
using Ambertune.Core.Import;

namespace Ambertune.App.Views;

/// <summary>
/// "Video to MP3": video files dropped anywhere on the page are converted. A drop without videos is left to the window
/// (music files join the library).
/// </summary>
public partial class ConvertView : UserControl
{
    public ConvertView() => InitializeComponent();

    private static string[] DroppedFiles(DragEventArgs e) => SongDrag.FilesIn(e.Data);

    private static bool HasVideos(string[] files) => files.Any(VideoFormats.IsVideo);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!HasVideos(DroppedFiles(e)))
        {
            OnDragLeave(sender, e); // not for this page: songs are added to the library by the window
            return;
        }

        e.Effects = DragDropEffects.Copy;
        DropOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        e.Handled = true;
    }

    // A resource reference (not the brush itself), so the outline follows a theme change.
    private void OnDragLeave(object sender, DragEventArgs e) => DropOutline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "DividerBrush");

    private void OnDrop(object sender, DragEventArgs e)
    {
        OnDragLeave(sender, e);
        var files = DroppedFiles(e);
        if (HasVideos(files) && DataContext is ConvertViewModel viewModel)
        {
            viewModel.AddFiles(files);
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }
}
