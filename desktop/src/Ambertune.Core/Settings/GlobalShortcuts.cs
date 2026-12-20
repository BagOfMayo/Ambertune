namespace Ambertune.Core.Settings;

/// <summary>What a global shortcut does (works from any app, also while Ambertune is in the background).</summary>
public enum GlobalAction
{
    PlayPause,
    Next,
    Previous,
    VolumeUp,
    VolumeDown,
    Like,
}

/// <summary>
/// A key combination for a global shortcut: modifiers plus one key, stored as text like "Ctrl+Alt+Space". The key is
/// a WPF <c>Key</c> name ("Space", "Right", "P", "F5", "D1"). It needs Ctrl, Alt or Win, so it doesn't take a key away
/// from every other program.
/// </summary>
public sealed record Hotkey(bool Ctrl, bool Alt, bool Shift, bool Win, string Key)
{
    /// <summary>"Ctrl+Alt+Space" (as stored), or null when it isn't one.</summary>
    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        bool ctrl = false, alt = false, shift = false, win = false;
        string? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "win": win = true; break;
                default:
                    if (key is not null)
                    {
                        return null; // two keys
                    }

                    key = part;
                    break;
            }
        }

        return key is null ? null : new Hotkey(ctrl, alt, shift, win, key);
    }

    /// <summary>Has Ctrl, Alt or Win (Shift alone would take the key from every program).</summary>
    public bool IsAllowed => Ctrl || Alt || Win;

    /// <summary>As stored: "Ctrl+Alt+Space".</summary>
    public override string ToString() => string.Join("+", Parts(Key));

    /// <summary>As shown: "Ctrl+Alt+→", "Ctrl+Shift+1".</summary>
    public string DisplayText => string.Join("+", Parts(KeyName(Key)));

    private IEnumerable<string> Parts(string key)
    {
        if (Ctrl) yield return "Ctrl";
        if (Alt) yield return "Alt";
        if (Shift) yield return "Shift";
        if (Win) yield return "Win";
        yield return key;
    }

    /// <summary>A key as people know it: "→" for Right, "1" for D1, "PgUp" for PageUp.</summary>
    public static string KeyName(string key) => key switch
    {
        "Right" => "→",
        "Left" => "←",
        "Up" => "↑",
        "Down" => "↓",
        "Prior" or "PageUp" => "PgUp",
        "Next" or "PageDown" => "PgDn",
        "Return" or "Enter" => "Enter",
        "Back" => "Backspace",
        "OemPlus" => "=",
        "OemMinus" => "-",
        "OemComma" => ",",
        "OemPeriod" => ".",
        _ when key.Length == 2 && key[0] == 'D' && char.IsAsciiDigit(key[1]) => key[1..],
        _ when key.StartsWith("NumPad", StringComparison.Ordinal) => "Num " + key[6..],
        _ => key,
    };
}

/// <summary>The global shortcuts: what each one does, its default, and the user's choice (in <see cref="AppSettings"/>).</summary>
public static class GlobalShortcuts
{
    public static IReadOnlyList<GlobalAction> Actions { get; } = Enum.GetValues<GlobalAction>();

    /// <summary>"Play or pause".</summary>
    public static string Describe(GlobalAction action) => action switch
    {
        GlobalAction.PlayPause => "Play or pause",
        GlobalAction.Next => "Next song",
        GlobalAction.Previous => "Previous song",
        GlobalAction.VolumeUp => "Volume up",
        GlobalAction.VolumeDown => "Volume down",
        GlobalAction.Like => "Like or unlike the playing song",
        _ => action.ToString(),
    };

    /// <summary>The default key combination, or null (off by default).</summary>
    public static Hotkey? Default(GlobalAction action) => action switch
    {
        GlobalAction.PlayPause => new Hotkey(true, true, false, false, "P"), // Ctrl+Alt+Space is often taken (IMEs, launchers)
        GlobalAction.Next => new Hotkey(true, true, false, false, "Right"),
        GlobalAction.Previous => new Hotkey(true, true, false, false, "Left"),
        GlobalAction.VolumeUp => new Hotkey(true, true, false, false, "Up"),
        GlobalAction.VolumeDown => new Hotkey(true, true, false, false, "Down"),
        _ => null,
    };

    /// <summary>The key combination set for <paramref name="action"/> (the default unless the user changed it); null: off.</summary>
    public static Hotkey? For(AppSettings settings, GlobalAction action) =>
        settings.GlobalShortcuts is { } chosen && chosen.TryGetValue(action.ToString(), out var text)
            ? Parse(text)
            : Default(action);

    /// <summary>All of them, as set.</summary>
    public static Dictionary<GlobalAction, Hotkey?> All(AppSettings settings) => Actions.ToDictionary(a => a, a => For(settings, a));

    /// <summary>Stores a choice: null when everything is the default (so later defaults apply), else every action.</summary>
    public static Dictionary<string, string>? ToSetting(IReadOnlyDictionary<GlobalAction, Hotkey?> chosen) =>
        Actions.All(a => Equals(chosen.GetValueOrDefault(a), Default(a)))
            ? null
            : Actions.ToDictionary(a => a.ToString(), a => chosen.GetValueOrDefault(a)?.ToString() ?? "");

    private static Hotkey? Parse(string text) => Hotkey.Parse(text) is { IsAllowed: true } hotkey ? hotkey : null;

    /// <summary>What's wrong with a set of choices (the same keys twice), or null.</summary>
    public static string? Problem(IReadOnlyDictionary<GlobalAction, Hotkey?> chosen)
    {
        var twice = chosen.Where(c => c.Value is not null).GroupBy(c => c.Value).FirstOrDefault(g => g.Count() > 1);
        return twice is null
            ? null
            : $"{twice.Key!.DisplayText} is set for both \"{Describe(twice.First().Key)}\" and \"{Describe(twice.Skip(1).First().Key)}\".";
    }
}
