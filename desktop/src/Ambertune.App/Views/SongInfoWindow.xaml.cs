using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;

namespace Ambertune.App.Views;

/// <summary>
/// Edits song info (title, artist, album...) for one song or many at once. Enter saves, Esc cancels. For several songs,
/// fields where they differ show "Several values (kept)" and only change if something is typed into them. "Find online"
/// fills the fields from MusicBrainz (and offers the album's cover); nothing is saved until Save.
/// </summary>
public partial class SongInfoWindow : Window
{
    private readonly SongInfoForm _form;
    private readonly Dictionary<SongField, TextBox> _boxes;

    private SongInfoWindow(Window? owner, SongInfoForm form)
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

        _form = form;
        _boxes = new Dictionary<SongField, TextBox>
        {
            [SongField.Title] = TitleBox,
            [SongField.Artist] = ArtistBox,
            [SongField.AlbumArtist] = AlbumArtistBox,
            [SongField.Album] = AlbumBox,
            [SongField.TrackNumber] = TrackBox,
            [SongField.DiscNumber] = DiscBox,
            [SongField.Year] = YearBox,
            [SongField.Genre] = GenreBox,
            [SongField.Lyrics] = LyricsBox,
        };

        Heading.Text = Title = form.Count == 1 ? "Edit song info" : $"Edit info of {form.Count} songs";
        Subheading.Text = form.FileName
                          ?? "Fields marked “Several values” keep each song's own value, unless you type something in them.";
        SaveButton.Content = form.Count == 1 ? "Save" : $"Save {form.Count} songs";
        RenameButton.Content = form.Count == 1 ? "Save and rename file" : "Save and rename files";
        RenameButton.ToolTip = $"Also renames the {(form.Count == 1 ? "file" : "files")} after the info, as set in Settings ({form.RenamePattern}), " +
                               "so the file name matches the info. A field a song doesn't have is left out.";
        foreach (var (field, box) in _boxes)
        {
            box.TextChanged += (_, _) => ShowRenamePreview();
            box.Text = form.Values[field];
            box.Tag = !form.IsMixed(field) ? null : SongInfoForm.IsNumber(field) ? "Several" : "Several values (kept)";
            if (SongInfoForm.IsNumber(field))
            {
                box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
                DataObject.AddPastingHandler(box, OnPastingNumber);
            }
        }

        FindButton.Visibility = form.Online is null ? Visibility.Collapsed : Visibility.Visible;
        FindButton.ToolTip = form.Count == 1
            ? "Look the song up on MusicBrainz, the free music encyclopedia, and fill in its info (and its album's cover)"
            : "Look the album up on MusicBrainz, the free music encyclopedia, and fill in each song's info (and the cover)";

        // Lyrics belong to one song: with several, the box is hidden and every song keeps its own.
        LyricsArea.Visibility = form.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        LyricsBox.Tag = "Type or paste the lyrics";
        if (form.LrcFile is { } lrc)
        {
            LyricsHint.Text = $"The lyrics page shows the lyrics in “{System.IO.Path.GetFileName(lrc)}” (next to the song) while this is empty. " +
                              "Lyrics typed here are saved into the song file and are shown instead.";
        }

        LyricsBox.TextChanged += (_, _) => ShowLyricsSummary();
        ShowLyrics(form.FocusLyrics);

        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
        DialogBackdrop.CloseOnClickOutside(this, () => DialogResult = false); // a click on Ambertune behind it: like Cancel
        SizeChanged += (_, e) =>
        {
            if (e.HeightChanged && IsLoaded)
            {
                KeepOnScreen(); // the lyrics folding out makes it taller
            }
        };
        Loaded += (_, _) =>
        {
            ShowRenamePreview();
            if (form.FocusLyrics && form.Count == 1)
            {
                LyricsBox.Focus();
                LyricsBox.CaretIndex = LyricsBox.Text.Length;
                LyricsBox.ScrollToEnd();
                return;
            }

            var first = form.Count == 1 ? TitleBox : AlbumBox;
            first.Focus();
            first.SelectAll();
            if (form.StartFindOnline && form.Online is not null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => OnFind(this, new RoutedEventArgs()));
            }
        };
    }

    // The "Lyrics" label (or its chevron) was clicked, or toggled with the keyboard.
    private void OnLyricsToggled(object sender, RoutedEventArgs e)
    {
        var shown = LyricsToggle.IsChecked == true;
        ShowLyrics(shown);
        if (shown && IsLoaded)
        {
            LyricsBox.Focus();
            LyricsBox.CaretIndex = LyricsBox.Text.Length;
        }
    }

    private void ShowLyrics(bool shown)
    {
        LyricsToggle.IsChecked = shown;
        LyricsBody.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        LyricsChevron.Text = shown ? "\uE70E" : "\uE70D"; // up: fold away; down: fold out
        System.Windows.Automation.AutomationProperties.SetName(LyricsToggle, shown ? "Hide lyrics" : "Show lyrics");
        ShowLyricsSummary();
    }

    // While folded away: whether the song has lyrics.
    private void ShowLyricsSummary()
    {
        if (LyricsToggle.IsChecked == true)
        {
            LyricsSummary.Text = "";
            return;
        }

        var lines = LyricsBox.Text.Split('\n').Count(line => line.Trim().Length > 0);
        LyricsSummary.Text = lines switch
        {
            0 when _form.LrcFile is not null => "none in the file (a .lrc file next to it is shown)",
            0 => "none",
            1 => "1 line",
            _ => $"{lines} lines",
        };
    }

    // Moves the window up when growing would push its bottom off the screen it's on.
    private void KeepOnScreen()
    {
        var area = SystemParameters.WorkArea;
        var onThisScreen = Left + ActualWidth > area.Left && Left < area.Right && Top >= area.Top && Top < area.Bottom;
        if (onThisScreen && Top + ActualHeight > area.Bottom)
        {
            Top = Math.Max(area.Top, area.Bottom - ActualHeight);
        }
    }

    // What "Save and rename" would call the file, kept up to date while typing.
    private void ShowRenamePreview()
    {
        if (_form.Count > 1)
        {
            RenamePreview.Text = $"“Save and rename files” also names each file after its own info: {_form.RenamePattern}";
            return;
        }

        RenamePreview.Text = _form.RenamedFileName(_boxes.ToDictionary(pair => pair.Key, pair => pair.Value.Text)) is { } name
            ? $"“Save and rename file” names it: {name}"
            : "";
    }

    /// <summary>Shows the editor; true when the user saved (the form then holds the new values).</summary>
    public static bool Edit(Window? owner, SongInfoForm form) => new SongInfoWindow(owner, form).ShowDialog() == true;

    private static void OnPastingNumber(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !text.Trim().All(char.IsAsciiDigit))
        {
            e.CancelCommand();
        }
    }

    private void OnSaveAndRename(object sender, RoutedEventArgs e)
    {
        _form.RenameFiles = true;
        OnSave(sender, e);
        if (DialogResult != true)
        {
            _form.RenameFiles = false; // a field was invalid: nothing was saved
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        foreach (var (field, box) in _boxes)
        {
            _form.Values[field] = box.Text;
        }

        if (_form.Validate() is { } error)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (sender == SaveButton)
        {
            _form.RenameFiles = false;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    // "Find online": searches with what the fields say now, then fills them with the chosen album's info.
    private void OnFind(object sender, RoutedEventArgs e)
    {
        if (_form.Online is not { } online)
        {
            return;
        }

        string Shown(SongField field) => _boxes[field].Text.Trim();
        var artist = _form.Count == 1
            ? (Shown(SongField.Artist) is { Length: > 0 } a ? a : Shown(SongField.AlbumArtist))
            : (Shown(SongField.AlbumArtist) is { Length: > 0 } albumArtist ? albumArtist : Shown(SongField.Artist));
        var search = _form.Count == 1 ? Shown(SongField.Title) : Shown(SongField.Album);
        if (LookupWindow.Find(this, online, _form.SongsToMatch, _form.CurrentDiscs, search, artist) is not { } choice)
        {
            return;
        }

        foreach (var (field, box) in _boxes)
        {
            _form.Values[field] = box.Text; // what's typed so far, so filling starts from it
        }

        var filled = _form.Fill(choice.Proposals, choice.Fields);
        foreach (var field in filled)
        {
            var box = _boxes[field];
            box.Text = _form.Values[field];
            if (_form.HasOwnValues(field))
            {
                // A shorter hint in the narrower boxes, so it isn't cut off.
                box.Tag = field is SongField.TrackNumber or SongField.DiscNumber or SongField.Year ? "Per song"
                    : field == SongField.Genre ? "Each song's own"
                    : "Each song's own, from MusicBrainz";
            }

            box.SetResourceReference(BorderBrushProperty, "AccentBrush"); // filled in from MusicBrainz
        }

        _form.NewCover = choice.Cover?.Data;
        CoverPreview.Source = choice.Cover?.Preview;
        CoverText.Text = _form.Count == 1
            ? "The album's cover from the Cover Art Archive. It's saved into the song's file along with the info."
            : $"The album's cover from the Cover Art Archive. It's saved into the {_form.Count} songs' files along with the info.";
        CoverRow.Visibility = choice.Cover is null ? Visibility.Collapsed : Visibility.Visible;

        var matched = choice.Proposals.Count(p => p is not null);
        var year = choice.Album.Year > 0 ? $" ({choice.Album.Year})" : "";
        LookupNote.Text = $"Filled in from MusicBrainz: “{choice.Album.Title}” by {choice.Album.AlbumArtist}{year}" +
                          (_form.Count == 1 ? "" : matched == _form.Count ? $", all {matched} songs matched" : $", {matched} of {_form.Count} songs matched (the others keep theirs)") +
                          ". Check the fields, then save.";
        LookupNote.Visibility = Visibility.Visible;
        ShowRenamePreview();
        SaveButton.Focus();
    }

    private void OnDropCover(object sender, RoutedEventArgs e)
    {
        _form.NewCover = null;
        CoverRow.Visibility = Visibility.Collapsed;
    }
}
