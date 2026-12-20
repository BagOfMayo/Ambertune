using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Import;
using Ambertune.Core.Import.Tools;

namespace Ambertune.App.ViewModels;

/// <summary>One helper program: whether it's on this PC, its version, and downloading or updating it.</summary>
public sealed partial class ToolEntry : ObservableObject
{
    private readonly ToolsViewModel _owner;
    private CancellationTokenSource? _download;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isInstalled;

    [ObservableProperty]
    private string _statusText = "Checking…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isBusy;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isOwnCopy;

    public ToolEntry(ToolKind kind, ToolsViewModel owner)
    {
        Kind = kind;
        _owner = owner;
        Package = ToolInstaller.Package(kind);
    }

    public ToolKind Kind { get; }

    public ToolPackage Package { get; }

    public string Name => Package.Name;

    public string DownloadText => $"Download {Name} ({Package.ApproximateMegabytes} MB)";

    public bool CanInstall => !IsInstalled && !IsBusy;

    public string? Version { get; private set; }

    internal void Show(ToolInfo? info, string missingText)
    {
        if (IsBusy)
        {
            return; // downloading or updating: its own status is shown
        }

        IsInstalled = info is not null;
        IsOwnCopy = info?.IsOwnCopy == true;
        Version = info?.Version;
        StatusText = info is null
            ? missingText
            : $"{(info.Version is { } v ? $"Version {v}" : "Installed")} · {(info.IsOwnCopy ? "downloaded by Ambertune" : "found on this PC")}";
    }

    [RelayCommand]
    private Task InstallAsync() => _owner.InstallAsync(this);

    [RelayCommand]
    private void CancelDownload() => _download?.Cancel();

    internal CancellationToken StartDownload()
    {
        _download = new CancellationTokenSource();
        return _download.Token;
    }

    internal void EndDownload()
    {
        _download?.Dispose();
        _download = null;
    }
}

/// <summary>
/// The helper program Video to MP3 can use: FFmpeg (optional, reads more formats). It's downloaded only when the user
/// asks.
/// </summary>
public sealed partial class ToolsViewModel : ObservableObject
{
    private readonly ToolLocator _locator;
    private readonly ToolInstaller _installer;
    private readonly IDialogService _dialogs;
    private readonly NotificationService _notifications;
    private int _refreshing;

    public ToolsViewModel(ToolLocator locator, ToolInstaller installer, IDialogService dialogs, NotificationService notifications)
    {
        _locator = locator;
        _installer = installer;
        _dialogs = dialogs;
        _notifications = notifications;
        Ffmpeg = new ToolEntry(ToolKind.Ffmpeg, this);
        _locator.ToolsChanged += async (_, _) => await RefreshAsync();
    }

    public ToolEntry Ffmpeg { get; }

    /// <summary>Raised after the found programs changed (e.g. FFmpeg was installed), so pages can update their texts.</summary>
    public event EventHandler? Refreshed;

    /// <summary>Checks which programs are there. Cheap after the first time (versions are remembered).</summary>
    public async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }

        try
        {
            // What's there shows at once; the version follows.
            Ffmpeg.Show(_locator.Peek(ToolKind.Ffmpeg), "Not installed · optional: reads more video formats");
            Refreshed?.Invoke(this, EventArgs.Empty);

            var ffmpeg = await _locator.GetAsync(ToolKind.Ffmpeg);
            Ffmpeg.Show(ffmpeg, "Not installed · optional: reads more video formats");
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }

        Refreshed?.Invoke(this, EventArgs.Empty);
    }

    internal async Task InstallAsync(ToolEntry tool)
    {
        if (tool.IsBusy || tool.IsInstalled)
        {
            return;
        }

        var package = tool.Package;
        var message = $"FFmpeg is a free, open-source converter that reads nearly every video and audio format. Ambertune will download it from {package.Publisher} (about {package.ApproximateMegabytes} MB), " +
                      "check it against the publisher's checksum, and keep it in its own data folder.";
        if (!_dialogs.Confirm($"Download {package.Name}?", message, "Download"))
        {
            return;
        }

        tool.IsBusy = true;
        tool.Progress = 0;
        tool.StatusText = "Downloading…";
        var cancellation = tool.StartDownload();
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                tool.Progress = p.Total is > 0 ? (double)p.Received / p.Total.Value : 0;
                tool.StatusText = p.Total is > 0
                    ? $"Downloading… {p.Received / 1048576.0:0.0} of {p.Total.Value / 1048576.0:0.0} MB"
                    : $"Downloading… {p.Received / 1048576.0:0.0} MB";
            });
            await _installer.InstallAsync(tool.Kind, progress, cancellation);
            _notifications.Show($"{package.Name} is installed.");
        }
        catch (OperationCanceledException)
        {
            _notifications.Show($"Stopped downloading {package.Name}.");
        }
        catch (ImportException ex)
        {
            _notifications.Show(ex.Message, isError: true);
        }
        finally
        {
            tool.EndDownload();
            tool.IsBusy = false;
            await RefreshAsync();
        }
    }
}
