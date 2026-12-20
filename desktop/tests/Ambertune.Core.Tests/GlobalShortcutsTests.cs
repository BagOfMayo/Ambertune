using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

public sealed class GlobalShortcutsTests
{
    [Fact]
    public void AHotkey_ReadsAndWritesItsText_AndShowsKeysAsPeopleKnowThem()
    {
        var hotkey = Hotkey.Parse("Ctrl + Alt + Right")!;
        Assert.Equal(new Hotkey(true, true, false, false, "Right"), hotkey);
        Assert.Equal("Ctrl+Alt+Right", hotkey.ToString());
        Assert.Equal("Ctrl+Alt+→", hotkey.DisplayText);
        Assert.Equal("Ctrl+Shift+1", new Hotkey(true, false, true, false, "D1").DisplayText);
        Assert.Null(Hotkey.Parse(""));
        Assert.Null(Hotkey.Parse("Ctrl+Alt"));
        Assert.Null(Hotkey.Parse("Ctrl+A+B"));
        Assert.False(Hotkey.Parse("Shift+P")!.IsAllowed);
        Assert.True(Hotkey.Parse("Win+P")!.IsAllowed);
    }

    [Fact]
    public void TheDefaults_AreUsedUntilChanged_AndAChoiceIsStoredWhole()
    {
        var settings = new AppSettings();
        Assert.Equal("Ctrl+Alt+P", GlobalShortcuts.For(settings, GlobalAction.PlayPause)!.ToString());
        Assert.Null(GlobalShortcuts.For(settings, GlobalAction.Like));

        var chosen = GlobalShortcuts.All(settings);
        Assert.Null(GlobalShortcuts.ToSetting(chosen)); // all defaults: nothing stored
        chosen[GlobalAction.Like] = Hotkey.Parse("Ctrl+Alt+L");
        chosen[GlobalAction.VolumeUp] = null;
        settings.GlobalShortcuts = GlobalShortcuts.ToSetting(chosen);
        Assert.Equal("Ctrl+Alt+L", settings.GlobalShortcuts!["Like"]);
        Assert.Equal("", settings.GlobalShortcuts["VolumeUp"]);
        Assert.Equal("Ctrl+Alt+L", GlobalShortcuts.For(settings, GlobalAction.Like)!.ToString());
        Assert.Null(GlobalShortcuts.For(settings, GlobalAction.VolumeUp)); // off stays off

        settings.GlobalShortcuts["Next"] = "Shift+N"; // not allowed (hand-edited file): off
        Assert.Null(GlobalShortcuts.For(settings, GlobalAction.Next));
    }

    [Fact]
    public void TheSameKeysTwice_IsAProblem()
    {
        var chosen = GlobalShortcuts.All(new AppSettings());
        Assert.Null(GlobalShortcuts.Problem(chosen));
        chosen[GlobalAction.Like] = Hotkey.Parse("Ctrl+Alt+P");
        Assert.Contains("Ctrl+Alt+P is set for both", GlobalShortcuts.Problem(chosen));
    }
}
