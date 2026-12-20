namespace Ambertune.Core;

/// <summary>
/// Locations of Ambertune's own data. What belongs to a profile (its settings, library database, pictures, queue and
/// backups) is in the profile's own folder; what all profiles share (the log, helper programs, scratch space and where
/// the windows were) is in the data folder itself.
/// </summary>
public sealed class AppPaths
{
    /// <summary>Environment variable that overrides the data folder (another Ambertune can run beside yours with it).</summary>
    public const string DataDirectoryVariable = "AMBERTUNE_DATA_DIR";

    /// <summary>One folder for everything, the profile's too (tests use this).</summary>
    public AppPaths(string? dataDirectory = null)
        : this(dataDirectory ?? DefaultDataDirectory(), null)
    {
    }

    private AppPaths(string dataDirectory, string? profileDirectory)
    {
        DataDirectory = dataDirectory;
        ProfileDirectory = profileDirectory ?? dataDirectory;

        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ProfileDirectory);
        Directory.CreateDirectory(CoversDirectory);
    }

    /// <summary>The paths for a profile whose files are in <paramref name="profileDirectory"/>.</summary>
    public static AppPaths ForProfile(string dataDirectory, string profileDirectory) => new(dataDirectory, profileDirectory);

    /// <summary>The data folder: the one AMBERTUNE_DATA_DIR names, or else %LOCALAPPDATA%\Ambertune.</summary>
    public static string DefaultDataDirectory() =>
        NullIfBlank(Environment.GetEnvironmentVariable(DataDirectoryVariable))
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ambertune");

    /// <summary>The log file in a data folder (shared by all profiles).</summary>
    public static string LogFileIn(string dataDirectory) => Path.Combine(dataDirectory, "ambertune.log");

    /// <summary>The data folder, by default %LOCALAPPDATA%\Ambertune: what all profiles share.</summary>
    public string DataDirectory { get; }

    /// <summary>The open profile's folder (Profiles\&lt;id&gt; in the data folder).</summary>
    public string ProfileDirectory { get; }

    public string SettingsFile => Path.Combine(ProfileDirectory, "settings.json");

    public string DatabaseFile => Path.Combine(ProfileDirectory, "library.db");

    public string CoversDirectory => Path.Combine(ProfileDirectory, "covers");

    /// <summary>The queue and position when Ambertune last closed (for picking up where you left off).</summary>
    public string SessionFile => Path.Combine(ProfileDirectory, "playback.json");

    /// <summary>Backups Ambertune makes by itself: the library as it was, before a restore replaced parts of it.</summary>
    public string BackupsDirectory => Path.Combine(ProfileDirectory, "Backups");

    public string LogFile => LogFileIn(DataDirectory);

    /// <summary>What every profile shares: where the main window and the mini player were.</summary>
    public string SharedSettingsFile => Path.Combine(DataDirectory, "app.json");

    /// <summary>Helper programs Ambertune downloaded when asked (FFmpeg).</summary>
    public string ToolsDirectory => Path.Combine(DataDirectory, "tools");

    /// <summary>Scratch space for conversions and downloads in progress; emptied at startup.</summary>
    public string WorkDirectory => Path.Combine(DataDirectory, "work");

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
