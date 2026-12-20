using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Import;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

public enum ImportJobState
{
    Waiting,
    Running,
    Done,
    Failed,
    Canceled,
}

/// <summary>What finished jobs offer: playing the new song, showing it in Explorer, editing its info.</summary>
public sealed class ImportJobServices(PlayerService player, SongActions actions)
{
    public PlayerService Player { get; } = player;

    public SongActions Actions { get; } = actions;
}

/// <summary>
/// One conversion in a page's list: what it works on, how far it got, and the new song when it's done.
/// Jobs run one after another (see <see cref="ImportQueue"/>), in the background: the rest of the app keeps working.
/// </summary>
public abstract partial class ImportJob : ObservableObject
{
    private CancellationTokenSource? _cancellation;

    [ObservableProperty]
    private string _title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsRunning), nameof(IsDone), nameof(CanRetry), nameof(StateIcon), nameof(StateName))]
    private ImportJobState _state = ImportJobState.Waiting;

    [ObservableProperty]
    private string _status = "Waiting…";

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isIndeterminate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoverId))]
    private Track? _song;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry), nameof(SuggestsFfmpeg))]
    private ImportException? _error;

    protected ImportJob(string title, ImportJobServices services)
    {
        _title = title;
        Services = services;
    }

    public event EventHandler? RetryRequested;

    public event EventHandler? RemoveRequested;

    protected ImportJobServices Services { get; }

    /// <summary>Waiting or running.</summary>
    public bool IsActive => State is ImportJobState.Waiting or ImportJobState.Running;

    public bool IsRunning => State == ImportJobState.Running;

    public bool IsDone => State == ImportJobState.Done;

    public bool CanRetry => State == ImportJobState.Canceled || (State == ImportJobState.Failed && (Error?.CanRetry ?? true));

    /// <summary>The failure would go away with FFmpeg installed.</summary>
    public bool SuggestsFfmpeg => Error?.Reason is ImportFailure.Unreadable;

    public string? CoverId => Song?.CoverId;

    /// <summary>Segoe MDL2 glyph for the state (shown until the new song's cover is there).</summary>
    public string StateIcon => State switch
    {
        ImportJobState.Waiting => "",
        ImportJobState.Running => RunningIcon,
        ImportJobState.Done => "",
        ImportJobState.Failed => "",
        _ => "",
    };

    /// <summary>Shown while the job runs: the convert symbol.</summary>
    protected virtual string RunningIcon => "\uE8AB";

    /// <summary>For screen readers and tests.</summary>
    public string StateName => State.ToString();

    /// <summary>The work itself; returns the new song.</summary>
    protected abstract Task<Track> RunAsync(IProgress<ImportProgress> progress, CancellationToken cancellationToken);

    protected virtual string DescribeDone(Track song) => $"Added to your library as \"{Path.GetFileName(song.FilePath)}\".";

    protected virtual string DescribeProgress(ImportProgress progress)
    {
        var percent = progress.Fraction is { } f ? $" {f * 100:0}%" : "";
        var detail = progress.Detail is { } d ? $" · {d}" : "";
        return progress.Stage switch
        {
            ImportStage.Converting => $"Converting to MP3…{percent}",
            _ => "Adding to your library…",
        };
    }

    internal async Task ExecuteAsync()
    {
        if (State != ImportJobState.Waiting)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        Error = null;
        Progress = 0;
        IsIndeterminate = true;
        Status = "Starting…";
        State = ImportJobState.Running;
        try
        {
            var song = await RunAsync(new Progress<ImportProgress>(Show), cancellation.Token);
            Song = song;
            Progress = 1;
            State = ImportJobState.Done;
            Status = DescribeDone(song);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            State = ImportJobState.Canceled;
            Status = "Canceled.";
        }
        catch (ImportException ex)
        {
            Log.Warn($"'{Title}' failed ({ex.Reason}): {ex.Message}", ex.InnerException);
            Error = ex;
            State = ImportJobState.Failed;
            Status = ex.Message;
        }
        catch (Exception ex)
        {
            Log.Error($"'{Title}' failed.", ex);
            State = ImportJobState.Failed;
            Status = $"Something went wrong: {ex.Message}";
        }
        finally
        {
            _cancellation = null;
            IsIndeterminate = false;
        }
    }

    // Progress<T> delivers reports a little later on the UI thread; ignore any that arrive after the job ended (or
    // while it's stopping, so "Canceling…" stays up).
    private void Show(ImportProgress progress)
    {
        if (State != ImportJobState.Running || _cancellation?.IsCancellationRequested == true)
        {
            return;
        }

        IsIndeterminate = progress.Fraction is null;
        Progress = progress.Fraction ?? 0;
        Status = DescribeProgress(progress);
    }

    [RelayCommand]
    private void Cancel()
    {
        if (State == ImportJobState.Waiting)
        {
            State = ImportJobState.Canceled;
            Status = "Canceled.";
        }
        else
        {
            _cancellation?.Cancel();
            Status = "Canceling…";
        }
    }

    [RelayCommand]
    private void Retry()
    {
        if (!CanRetry)
        {
            return;
        }

        Error = null;
        Status = "Waiting…";
        State = ImportJobState.Waiting;
        RetryRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Play()
    {
        if (Song is { } song)
        {
            _ = Services.Player.PlayAsync([song], 0);
        }
    }

    [RelayCommand]
    private void ShowInFolder()
    {
        if (Song is { } song)
        {
            Services.Actions.ShowInExplorer(song);
        }
    }

    [RelayCommand]
    private Task EditInfoAsync() => Song is { } song ? Services.Actions.Info.EditAsync([song]) : Task.CompletedTask;

    [RelayCommand]
    private void Remove()
    {
        if (!IsActive)
        {
            RemoveRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>A page's list of jobs, newest first. Runs them one at a time, oldest first.</summary>
public sealed partial class ImportQueue : ObservableObject
{
    private bool _pumping;

    public ObservableCollection<ImportJob> Jobs { get; } = [];

    /// <summary>Jobs waiting or running.</summary>
    public int ActiveCount => Jobs.Count(j => j.IsActive);

    public bool HasFinished => Jobs.Any(j => !j.IsActive);

    /// <summary>A job finished (done or failed; not canceled).</summary>
    public event EventHandler<ImportJob>? JobFinished;

    public void Add(ImportJob job)
    {
        job.RetryRequested += (_, _) => _ = PumpAsync();
        job.RemoveRequested += (_, _) =>
        {
            Jobs.Remove(job);
            Changed();
        };
        job.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ImportJob.State))
            {
                Changed();
            }
        };
        Jobs.Insert(0, job);
        Changed();
        _ = PumpAsync();
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var job in Jobs.Where(j => !j.IsActive).ToList())
        {
            Jobs.Remove(job);
        }

        Changed();
    }

    public void CancelAll()
    {
        foreach (var job in Jobs.Where(j => j.IsActive).ToList())
        {
            job.CancelCommand.Execute(null);
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(HasFinished));
    }

    private async Task PumpAsync()
    {
        if (_pumping)
        {
            return;
        }

        _pumping = true;
        try
        {
            while (Jobs.LastOrDefault(j => j.State == ImportJobState.Waiting) is { } next)
            {
                await next.ExecuteAsync();
                if (next.State is ImportJobState.Done or ImportJobState.Failed)
                {
                    JobFinished?.Invoke(this, next);
                }
            }
        }
        finally
        {
            _pumping = false;
        }
    }
}
