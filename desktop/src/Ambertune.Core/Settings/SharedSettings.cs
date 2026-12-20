namespace Ambertune.Core.Settings;

/// <summary>
/// What all profiles share, in app.json in the data folder: where the main window and the mini player were. (Every
/// other setting is the profile's own, in its settings.json.)
/// </summary>
public sealed class SharedSettings
{
    public WindowPlacement? Window { get; set; }

    public WindowPlacement? MiniPlayerPlacement { get; set; }
}
