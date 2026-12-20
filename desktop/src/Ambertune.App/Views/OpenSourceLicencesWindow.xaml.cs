using System.Windows;
using Ambertune.App.Infrastructure;
using Ambertune.Core;

namespace Ambertune.App.Views;

/// <summary>Settings › Report a problem › Open-source licences: the works Ambertune uses, each with its licence.</summary>
public partial class OpenSourceLicencesWindow : Window
{
    private sealed record Row(string Name, string Line, string Licence, string Website, string? Note)
    {
        public Visibility NoteVisibility => string.IsNullOrEmpty(Note) ? Visibility.Collapsed : Visibility.Visible;
    }

    private OpenSourceLicencesWindow(Window? owner)
    {
        InitializeComponent();
        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        try
        {
            var (works, licences) = ThirdPartyNotices.ForWindows();
            WorksList.ItemsSource = works
                .Select(w => new Row(w.Name, $"{w.Licence} · {w.Copyright}", ThirdPartyNotices.LicenceFor(w, licences), w.Website, w.Note))
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn("The open-source licences couldn't be read.", ex);
        }
    }

    public static void Show(Window? owner) => new OpenSourceLicencesWindow(owner).ShowDialog();

    private void OnWebsite(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url })
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Warn("Opening a licence's website failed.", ex);
            }
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
