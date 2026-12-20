using System.Text.Json.Serialization;

namespace Ambertune.Core.Profiles;

/// <summary>
/// A profile: someone's own Ambertune, with its own music folder, library, likes, playlists, play history and settings.
/// Its files are in a folder of its own named by its id (so renaming it moves nothing); its name and colour are in
/// profile.json there.
/// </summary>
public sealed class Profile
{
    /// <summary>The name of its folder in Profiles; never changes.</summary>
    [JsonIgnore]
    public string Id { get; internal set; } = "";

    /// <summary>Its folder: Profiles\&lt;id&gt; in the data folder.</summary>
    [JsonIgnore]
    public string Folder { get; internal set; } = "";

    public string Name { get; set; } = "";

    /// <summary>The colour of its round picture, like "#8BBEFF" (one of <see cref="ProfileStore.Colors"/>).</summary>
    public string Color { get; set; } = "";

    /// <summary>Its picture's file in its folder (like "picture-3f2a9c1b.jpg"); null: its initial on its colour.</summary>
    public string? Picture { get; set; }

    public DateTime CreatedUtc { get; set; }

    /// <summary>When it was opened last; null: never.</summary>
    public DateTime? LastOpenedUtc { get; set; }
}

/// <summary>What a profile's tile shows besides its name: its music folder and how many songs its library has.</summary>
/// <param name="Songs">Null when its library can't be read.</param>
public sealed record ProfileSummary(string? MusicFolder, int? Songs);

/// <summary>Why the profiles show when Ambertune starts; None: a profile opens right away.</summary>
public enum PickerReason
{
    None,

    /// <summary>There's no profile yet: making the first one.</summary>
    FirstStart,

    /// <summary>Asked for (Switch profile).</summary>
    Asked,

    /// <summary>The profile that was to open couldn't be opened.</summary>
    OpenFailed,
}

/// <summary>What opens when Ambertune starts: a profile, or the profiles to choose from (and why).</summary>
public sealed record StartPlan(Profile? Profile, PickerReason Picker);

/// <summary>What Ambertune remembers about the profiles as a whole, in profiles.json in the data folder.</summary>
public sealed class ProfileState
{
    public int Version { get; set; } = 1;

    /// <summary>The id of the profile opened last: it opens at the next start.</summary>
    public string? Last { get; set; }
}
