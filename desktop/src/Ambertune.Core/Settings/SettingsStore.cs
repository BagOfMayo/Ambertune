using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ambertune.Core.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as JSON. A corrupt file falls back to defaults. With a shared file
/// (a profile's settings), where the windows were goes there instead, the same for every profile.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly string? _sharedPath;

    /// <param name="path">settings.json.</param>
    /// <param name="sharedPath">app.json, shared by all profiles; null keeps everything in settings.json.</param>
    public SettingsStore(string path, string? sharedPath = null)
    {
        _path = path;
        _sharedPath = sharedPath;
    }

    public AppSettings Load()
    {
        var settings = LoadOwn();
        if (_sharedPath is not null)
        {
            var shared = LoadShared();
            settings.Window = shared?.Window;
            settings.MiniPlayerPlacement = shared?.MiniPlayerPlacement;
        }

        return settings;
    }

    public void Save(AppSettings settings)
    {
        if (_sharedPath is null)
        {
            Write(_path, JsonSerializer.Serialize(settings, JsonOptions));
            return;
        }

        var own = JsonSerializer.SerializeToNode(settings, JsonOptions)!.AsObject();
        own.Remove(nameof(AppSettings.Window));
        own.Remove(nameof(AppSettings.MiniPlayerPlacement));
        Write(_path, own.ToJsonString(JsonOptions));
        var shared = new SharedSettings { Window = settings.Window, MiniPlayerPlacement = settings.MiniPlayerPlacement };
        Write(_sharedPath, JsonSerializer.Serialize(shared, JsonOptions));
    }

    private AppSettings LoadOwn()
    {
        try
        {
            if (File.Exists(_path))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), JsonOptions) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not read settings from '{_path}'; using defaults.", ex);
            TryBackupCorruptFile();
        }

        return new AppSettings();
    }

    private SharedSettings? LoadShared()
    {
        try
        {
            if (File.Exists(_sharedPath))
            {
                return JsonSerializer.Deserialize<SharedSettings>(File.ReadAllText(_sharedPath), JsonOptions);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not read '{_sharedPath}'; the windows open where they open first.", ex);
        }

        return null;
    }

    // A crash mid-write never leaves a truncated file: AtomicFile writes a temp file first.
    private static void Write(string path, string json)
    {
        try
        {
            AtomicFile.WriteAllText(path, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Could not save settings to '{path}'.", ex);
        }
    }

    private void TryBackupCorruptFile()
    {
        try
        {
            File.Copy(_path, _path + ".corrupt", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing else we can do.
        }
    }
}
