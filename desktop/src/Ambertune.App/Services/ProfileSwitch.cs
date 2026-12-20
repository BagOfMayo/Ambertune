namespace Ambertune.App.Services;

/// <summary>
/// Switch profile: the window closes and the profile's work is saved and ended, then the profiles show to choose from,
/// all in the same Ambertune (App does this when asked).
/// </summary>
public sealed class ProfileSwitch
{
    /// <summary>A switch was asked for: the window should close.</summary>
    public event EventHandler? Requested;

    /// <summary>Ambertune is closing to switch profile.</summary>
    public bool IsRequested { get; private set; }

    public void Request()
    {
        IsRequested = true;
        Requested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The window stayed open after all ("Stop and quit?" was answered No): no switch.</summary>
    public void Cancel() => IsRequested = false;
}
