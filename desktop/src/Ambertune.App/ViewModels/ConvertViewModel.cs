using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core.Import;
using Ambertune.Core.Models;

namespace Ambertune.App.ViewModels;

/// <summary>Converting one video file.</summary>
public sealed class VideoJob(string videoPath, VideoConverter converter, ImportJobServices services)
    : ImportJob(Path.GetFileName(videoPath), services)
{
    public string VideoPath { get; } = videoPath;

    protected override string RunningIcon => "\uE8AB";

    protected override Task<Track> RunAsync(IProgress<ImportProgress> progress, CancellationToken cancellationToken) =>
        converter.ConvertAsync(VideoPath, progress, cancellationToken);
}

/// <summary>"Video to MP3" page: drop or choose video files; each becomes an MP3 in the music folder. Works offline.</summary>
public sealed partial class ConvertViewModel : ObservableObject, IToolPage
{
    private readonly VideoConverter _converter;
    private readonly ImportJobServices _jobServices;
    private readonly IDialogService _dialogs;
    private readonly NotificationService _notifications;

    public ConvertViewModel(
        VideoConverter converter,
        ImportJobServices jobServices,
        ImportOptionsViewModel options,
        ToolsViewModel tools,
        IDialogService dialogs,
        NotificationService notifications)
    {
        _converter = converter;
        _jobServices = jobServices;
        _dialogs = dialogs;
        _notifications = notifications;
        Options = options;
        Tools = tools;
        Queue.JobFinished += OnJobFinished;
        Tools.Refreshed += (_, _) => OnPropertyChanged(nameof(EngineText));
    }

    public ImportQueue Queue { get; } = new();

    public ImportOptionsViewModel Options { get; }

    public ToolsViewModel Tools { get; }

    public bool IsShown { get; set; }

    public string EngineText => Tools.Ffmpeg.IsInstalled
        ? $"Converting with FFmpeg{(Tools.Ffmpeg.Version is { } v ? $" {v}" : "")}."
        : "Converting with Windows' built-in converter: works offline, nothing to install.";

    public string FormatsText => "MP4, M4V, MOV and WMV work with Windows alone, as do most AVI and MKV files. FFmpeg (optional) reads nearly any format.";

    [RelayCommand]
    private void ChooseVideos()
    {
        if (_dialogs.PickVideoFiles() is { Count: > 0 } files)
        {
            AddFiles(files);
        }
    }

    /// <summary>Queues the video files among <paramref name="paths"/> (from the file dialog or a drop).</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        var all = paths.Where(File.Exists).ToList();
        var videos = all.Where(VideoFormats.IsVideo).ToList();
        foreach (var video in videos)
        {
            Queue.Add(new VideoJob(video, _converter, _jobServices));
        }

        var skipped = all.Count - videos.Count;
        if (videos.Count == 0)
        {
            _notifications.Show("Only video files can be converted here (MP4, MOV, MKV, AVI...).", isError: true);
        }
        else if (skipped > 0)
        {
            _notifications.Show($"Skipped {skipped} {(skipped == 1 ? "file that isn't a video" : "files that aren't videos")}.");
        }
    }

    public Task OnShownAsync() => Tools.RefreshAsync();

    // A toast for jobs finishing while another page is open.
    private void OnJobFinished(object? sender, ImportJob job)
    {
        if (IsShown)
        {
            return;
        }

        _notifications.Show(job.IsDone ? $"Converted \"{job.Title}\": {job.Status}" : $"Couldn't convert \"{job.Title}\": {job.Status}",
            isError: !job.IsDone);
    }
}

/// <summary>A page with its own work queue (shown with a count in the sidebar while busy).</summary>
public interface IToolPage
{
    ImportQueue Queue { get; }

    /// <summary>Set while the page is the one on screen.</summary>
    bool IsShown { get; set; }

    /// <summary>The page was opened: refresh what may have changed (helper programs installed meanwhile...).</summary>
    Task OnShownAsync();
}
