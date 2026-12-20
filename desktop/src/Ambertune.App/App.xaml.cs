using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Ambertune.App.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.App.ViewModels;
using Ambertune.App.Views;
using Ambertune.Core;
using Ambertune.Core.Backup;
using Ambertune.Core.Lookup;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Import;
using Ambertune.Core.Import.Tools;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;
using Ambertune.Core.Profiles;
using Ambertune.Core.Settings;

namespace Ambertune.App;

/// <summary>Composition root: wires up services, opens the window and handles crashes gracefully.</summary>
public partial class App : Application
{
    private ServiceProvider? _services;
    private SingleInstance? _instance;
    private MainWindow? _window;
    private ProfileStore? _store;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown; // until the main window is up: closing a message before it mustn't end Ambertune
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled exception.", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };

        MainViewModel viewModel;
        try
        {
            var data = AppPaths.DefaultDataDirectory();
            Directory.CreateDirectory(data);
            Log.Initialize(AppPaths.LogFileIn(data));
            _instance = SingleInstance.Start(data, TimeSpan.FromSeconds(15));
            if (_instance is null)
            {
                Log.Info("Ambertune is open already; it was asked to come to the front.");
                Shutdown();
                return;
            }

            var store = new ProfileStore(data);
            _store = store;
            if (PlanStart(store, e.Args) is not { } plan || OpenProfile(data, store, plan) is not { } window)
            {
                Shutdown();
                return;
            }

            viewModel = Opened(window);
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed.", ex);
            MessageBox.Show($"Ambertune could not start:\n\n{ex.Message}", "Ambertune", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        await viewModel.InitializeAsync();
        (MainWindow as MainWindow)?.StartTourIfNew(); // the short tour, at the first start
        _ = _services?.GetRequiredService<UpdateService>().CheckAfterStartAsync(); // a newer Ambertune? (once a day)
    }

    // A profile's window is up: a second start brings it to the front.
    private MainViewModel Opened(MainWindow window)
    {
        var instance = _instance!;
        instance.ShowRequested = () => window.Dispatcher.BeginInvoke(() =>
        {
            window.BringToFront();
            instance.Shown();
        });
        return _services!.GetRequiredService<MainViewModel>();
    }

    // Switch profile, in this Ambertune: the window closes (it may stay open: "Stop and quit?"), the profile's work is
    // saved and ended as when quitting, then the profiles show. Closing them without choosing one quits.
    private async void SwitchProfile(MainWindow window, ProfileSwitch profileSwitch)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown; // the window closing mustn't end Ambertune
        window.Close();
        if (window.IsVisible)
        {
            profileSwitch.Cancel();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            return;
        }

        Log.Info("Switching profile.");
        try
        {
            CloseServices();
            _services = null;
            _window = null;
            MainWindow = null;
            SqliteConnection.ClearAllPools(); // the library file is let go

            var data = AppPaths.DefaultDataDirectory();
            if (OpenProfile(data, _store!, new StartPlan(null, PickerReason.Asked)) is not { } opened)
            {
                Shutdown();
                return;
            }

            var viewModel = Opened(opened);
            await viewModel.InitializeAsync();
            opened.StartTourIfNew();
            _ = _services?.GetRequiredService<UpdateService>().CheckAfterStartAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Switching profile failed.", ex);
            MessageBox.Show($"Ambertune couldn't switch profile:\n\n{ex.Message}", "Ambertune", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Closing(); // a new start waits until this one has ended, then opens
        CloseServices();
        Theme.Stop();
        if (_instance is not null)
        {
            Log.Info("Ambertune exited.");
            _instance.Dispose(); // the data folder is free: a new start can open now
        }

        base.OnExit(e);
    }

    // Saves where everything was and ends the profile's work: imports, playback, covers and tags waiting to be
    // written, the file watcher, scans and the phone link.
    private void CloseServices()
    {
        try
        {
            if (_services is not null)
            {
                var main = _services.GetRequiredService<MainViewModel>();
                main.SaveState();
                main.CancelImports(); // helper programs end with Ambertune anyway (job object); this tidies up

                // Stopping releases the playing song's file, so a cover waiting for it can be written now.
                _services.GetRequiredService<PlayerService>().Stop();
                _services.GetRequiredService<CoverService>().FlushWaiting(TimeSpan.FromSeconds(5));
                _services.GetRequiredService<TagEditService>().FlushWaiting(TimeSpan.FromSeconds(5));
                _services.Dispose(); // stops audio, the file watcher and any running scan
            }
        }
        catch (Exception ex)
        {
            Log.Error("Shutdown failed.", ex);
        }
    }

    // Opens the profile planned, or the one chosen from the profiles. When a profile can't be opened (its library is
    // damaged, say), the profiles show again with the reason. Null when the profiles were closed instead.
    private MainWindow? OpenProfile(string data, ProfileStore store, StartPlan plan)
    {
        var profile = plan.Profile;
        var reason = plan.Picker;
        string? error = null;
        while (true)
        {
            if (profile is null)
            {
                var (pickerTheme, pickerAccent) = PickerTheme(store);
                Theme.Apply(pickerTheme, pickerAccent);
                var dialogs = new PickerDialogs(() => Windows.OfType<ProfilePickerWindow>().FirstOrDefault(w => w.IsVisible));
                profile = ProfilePickerWindow.Choose(new ProfilePickerViewModel(store, reason, error, dialogs));
                if (profile is null)
                {
                    Log.Info("The profiles were closed without opening one.");
                    return null;
                }
            }

            MainWindow window;
            try
            {
                window = OpenMainWindow(data, profile);
            }
            catch (Exception ex)
            {
                Log.Error($"The profile \"{profile.Name}\" couldn't be opened.", ex);
                CloseProfile();
                error = $"\"{profile.Name}\" couldn't be opened: {ex.Message}";
                reason = PickerReason.OpenFailed;
                profile = null;
                continue;
            }

            try
            {
                store.MarkOpened(profile, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"The profile \"{profile.Name}\" couldn't be marked as opened last.", ex);
            }

            return window;
        }
    }

    // Builds the profile's services and shows its main window (in its own colours, so the window never flashes).
    private MainWindow OpenMainWindow(string data, Profile profile)
    {
        var paths = AppPaths.ForProfile(data, profile.Folder);
        Log.Info($"Ambertune starting (profile \"{profile.Name}\", folder: {paths.ProfileDirectory}).");
        WorkFolders.CleanAll(paths); // scratch files of conversions a crash interrupted
        _services = ConfigureServices(paths);
        var appSettings = _services.GetRequiredService<AppSettings>();
        Theme.Apply(appSettings.Theme, appSettings.Accent);
        CoverImageCache.Initialize(_services.GetRequiredService<CoverStore>());
        CoverDrop.Actions = _services.GetRequiredService<CoverActions>();
        SongDrop.Actions = _services.GetRequiredService<DropActions>();
        LikeButton.Actions = _services.GetRequiredService<LikeActions>();
        SoundMark.Actions = _services.GetRequiredService<EqualizerActions>();
        StarRating.Actions = _services.GetRequiredService<RatingActions>();
        SongLink.Navigation = _services.GetRequiredService<NavigationService>();
        SongLink.Actions = _services.GetRequiredService<SongActions>();
        ClickGuard.Start();

        var window = _services.GetRequiredService<MainWindow>();
        _window = window;
        MainWindow = window;

        // Switch profile: in this Ambertune (after the menu that asked has closed).
        var profileSwitch = _services.GetRequiredService<ProfileSwitch>();
        profileSwitch.Requested += (_, _) => Dispatcher.BeginInvoke(() => SwitchProfile(window, profileSwitch));

        window.Show();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        _services.GetRequiredService<PhoneLink>().StartIfPaired(); // paired phones can reach this PC
        return window;
    }

    // A profile that couldn't be opened: what was made for it goes, and its library file is let go.
    private void CloseProfile()
    {
        try
        {
            _window?.Close();
            _services?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Cleaning up after a profile that couldn't be opened failed.", ex);
        }

        _window = null;
        _services = null;
        SqliteConnection.ClearAllPools();
    }

    // The profiles show in the colours of the profile opened last (dark when there's none yet).
    private static (AppTheme Theme, string Accent) PickerTheme(ProfileStore store)
    {
        var all = store.GetAll();
        if (all.Count == 0)
        {
            return (AppTheme.Dark, "");
        }

        var settings = ProfileStore.ReadSettings(ProfileStartup.Last(all, store.LoadState()));
        return (settings.Theme, settings.Accent);
    }

    // What opens: the profile asked for (--profile or AMBERTUNE_PROFILE), the profiles to choose from, or the last one.
    private static StartPlan? PlanStart(ProfileStore store, string[] args) =>
        ProfileStartup.Plan(store, ProfileStartup.Asked(args, Environment.GetEnvironmentVariable(ProfileStartup.ProfileVariable)),
            ProfileStartup.WantsPicker(args), DateTime.UtcNow);

    private static ServiceProvider ConfigureServices(AppPaths paths)
    {
        var services = new ServiceCollection();

        // Core
        services.AddSingleton(paths);
        services.AddSingleton(new CurrentProfile(new ProfileStore(paths.DataDirectory), paths.ProfileDirectory));
        services.AddSingleton(new SettingsStore(paths.SettingsFile, paths.SharedSettingsFile));
        services.AddSingleton(sp => sp.GetRequiredService<SettingsStore>().Load());
        services.AddSingleton(new LibraryDatabase(paths.DatabaseFile));
        services.AddSingleton(new CoverStore(paths.CoversDirectory));
        services.AddSingleton<TrackRepository>();
        services.AddSingleton<PlaylistRepository>();
        services.AddSingleton<PendingCoverWriteRepository>();
        services.AddSingleton<ArtworkRepository>();
        services.AddSingleton<PendingTagWriteRepository>();
        services.AddSingleton<LikeRepository>();
        services.AddSingleton<PlayRepository>();
        services.AddSingleton<KeptDuplicateRepository>();
        services.AddSingleton<SongSoundRepository>();
        services.AddSingleton<HiddenSongRepository>();
        services.AddSingleton<LibraryBackup>();
        services.AddSingleton<LibraryScanner>();
        services.AddSingleton<LibraryService>();
        services.AddSingleton<PlaylistService>();
        services.AddSingleton<SmartPlaylistUpdates>();
        services.AddSingleton<DiscordUpdates>();
        services.AddSingleton<LikeService>();
        services.AddSingleton<SongSoundService>();
        services.AddSingleton<CoverService>();
        services.AddSingleton<ArtworkService>();
        services.AddSingleton<TagEditService>();
        services.AddSingleton<CoverCleanupService>();
        services.AddSingleton<GoneSongCleanup>();
        services.AddSingleton(sp =>
        {
            var equalizer = new Equalizer();
            EqualizerActions.Apply(equalizer, sp.GetRequiredService<AppSettings>());
            return equalizer;
        });
        services.AddSingleton<IAudioEngine>(sp => new NAudioEngine(sp.GetRequiredService<Equalizer>()));
        services.AddSingleton(sp => new PlayerService(sp.GetRequiredService<IAudioEngine>()));
        services.AddSingleton(sp => new SleepTimer(sp.GetRequiredService<PlayerService>()));
        services.AddSingleton(new PlaybackSessionStore(paths.SessionFile));
        services.AddSingleton(sp => new PlayHistoryService(
            sp.GetRequiredService<PlayRepository>(), sp.GetRequiredService<PlayerService>(), sp.GetRequiredService<LibraryService>()));
        services.AddSingleton<LoudnessService>();
        services.AddSingleton<AudioHashService>();
        services.AddSingleton<TrackLengthService>();
        services.AddSingleton<IFileRecycler, RecycleBin>();
        services.AddSingleton<DuplicateRemover>();
        services.AddSingleton<FileMoveService>();
        services.AddSingleton<IToolRunner, ProcessToolRunner>();
        services.AddSingleton<ToolLocator>();
        services.AddSingleton(_ => CreateHttpClient());
        services.AddSingleton<ToolInstaller>();
        services.AddSingleton<NewSongSaver>();
        services.AddSingleton<FileImporter>();
        services.AddSingleton<VideoConverter>();
        services.AddSingleton(_ => new MusicBrainzClient(CreateLookupHttpClient()));

        // UI
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<ICoverImageProcessor, CoverImageProcessor>();
        services.AddSingleton<ImportJobServices>();
        services.AddSingleton<ImportOptionsViewModel>();
        services.AddSingleton<ToolsViewModel>();
        services.AddSingleton<ConvertViewModel>();
        services.AddSingleton<NotificationService>();
        services.AddSingleton<UndoActions>();
        services.AddSingleton<BackupActions>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<LibraryBrowser>();
        services.AddSingleton<CoverActions>();
        services.AddSingleton<SongInfoActions>();
        services.AddSingleton<LikeActions>();
        services.AddSingleton<RatingActions>();
        services.AddSingleton<CoverCleanup>();
        services.AddSingleton<SongActions>();
        services.AddSingleton<PlaylistFileActions>();
        services.AddSingleton<DropActions>();
        services.AddSingleton<TrackListServices>();
        services.AddSingleton<SongsViewModel>();
        services.AddSingleton<ArtistsViewModel>();
        services.AddSingleton<AlbumsViewModel>();
        services.AddSingleton<QueueViewModel>();
        services.AddSingleton<PlaylistViewModel>();
        services.AddSingleton<LyricsViewModel>();
        services.AddSingleton<GlobalHotkeys>();
        services.AddSingleton<ShortcutsViewModel>();
        services.AddSingleton<HiddenSongsViewModel>();
        services.AddSingleton<SongPageViewModel>();
        services.AddSingleton<LikedViewModel>();
        services.AddSingleton<StatsViewModel>();
        services.AddSingleton<GenresViewModel>();
        services.AddSingleton<YearsViewModel>();
        services.AddSingleton<DuplicatesViewModel>();
        services.AddSingleton<TidyUpViewModel>();
        services.AddSingleton<PlaylistsViewModel>();
        services.AddSingleton<MiniPlayerOptions>();
        services.AddSingleton<EqualizerActions>();
        services.AddSingleton<NowPlayingViewModel>();
        services.AddSingleton<BigCoverViewModel>();
        services.AddSingleton<WindowsMediaControls>();
        services.AddSingleton<ProfileSwitch>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<PhoneLink>();
        services.AddSingleton<IPickerDialogs>(_ => new PickerDialogs(() =>
            Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Current?.MainWindow));
        services.AddSingleton<ProfileMenuViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// For "Find online" (MusicBrainz and the Cover Art Archive): it sends what the user searches for, and nothing else
    /// about them. The client names Ambertune on every request itself.
    /// </summary>
    private static System.Net.Http.HttpClient CreateLookupHttpClient() =>
        new(new System.Net.Http.SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

    /// <summary>For downloading FFmpeg when the user asks. Sends no personal information.</summary>
    private static System.Net.Http.HttpClient CreateHttpClient()
    {
        var client = new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(20),
        })
        {
            Timeout = TimeSpan.FromSeconds(60), // until the response starts; big downloads then stream
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Ambertune/{ProblemReport.Version}"); // (GitHub turns away requests without one)
        return client;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception.", e.Exception);
        MessageBox.Show($"Something went wrong:\n\n{e.Exception.Message}\n\nDetails were written to the log file.",
            "Ambertune", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
