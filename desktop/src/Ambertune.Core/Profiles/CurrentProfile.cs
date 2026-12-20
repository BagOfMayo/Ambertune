namespace Ambertune.Core.Profiles;

/// <summary>The profile Ambertune has open, and the other profiles (whose music folders may overlap its own).</summary>
public sealed class CurrentProfile
{
    private readonly ProfileStore _store;

    public CurrentProfile(ProfileStore store, string profileDirectory)
    {
        _store = store;
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileDirectory));
        Profile = store.GetAll().FirstOrDefault(p =>
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Folder)), folder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The open profile; null with one folder for everything (as tests use).</summary>
    public Profile? Profile { get; }

    /// <summary>The open profile's picture file; null when it has none.</summary>
    public string? PicturePath => Profile is { } open ? ProfileStore.PicturePath(open) : null;

    /// <summary>The other profiles whose music folder overlaps <paramref name="folder"/>.</summary>
    public IReadOnlyList<SharedFolder> SharingWith(string folder) =>
        Profile is not { } open
            ? []
            : FolderSharing.With(folder, _store.GetAll().Where(p => p.Id != open.Id).Select(p => (p, ProfileStore.ReadSettings(p).MusicFolder)));

    /// <summary>What's wrong with <paramref name="name"/> as the open profile's new name; null when it can be used.</summary>
    public string? CheckName(string name) => ProfileStore.CheckName(name, _store.GetAll().Where(p => p.Id != Profile?.Id));

    /// <summary>Renames the open profile; returns what's wrong with the name instead (nothing changes then).</summary>
    public string? Rename(string name) => Profile is { } open ? _store.Rename(open, name) : "There's no profile open.";

    /// <summary>Gives the open profile a picture (made square and small already, as <paramref name="extension"/>).</summary>
    public void SetPicture(byte[] image, string extension)
    {
        if (Profile is { } open)
        {
            _store.SetPicture(open, image, extension);
        }
    }

    /// <summary>The open profile shows its initial on its colour again.</summary>
    public void RemovePicture()
    {
        if (Profile is { } open)
        {
            _store.RemovePicture(open);
        }
    }
}
