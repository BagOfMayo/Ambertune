using System.Windows.Controls;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// The mini player's menu (right-click the mini player, or the mini player button in the player bar): show or hide its
/// parts, and how see-through its background is. Ticking stays in the menu (the tick follows at once); a click outside
/// it, or on the mini player button, closes it.
/// </summary>
internal static class MiniPlayerMenu
{
    private const string Check = "";

    /// <param name="switchHeader">The last item ("Back to the full window" or "Open the mini player").</param>
    public static void Fill(ItemCollection items, MiniPlayerOptions options, string switchHeader, string switchGlyph, Action switchAction)
    {
        items.Add(Toggle("Show cover", () => options.ShowCover, () => options.ShowCover = !options.ShowCover));
        items.Add(Toggle("Show artist", () => options.ShowArtist, () => options.ShowArtist = !options.ShowArtist));
        items.Add(Toggle("Show like button", () => options.ShowLike, () => options.ShowLike = !options.ShowLike));
        items.Add(Toggle("Show volume button", () => options.ShowVolume, () => options.ShowVolume = !options.ShowVolume));
        items.Add(Toggle("Show position bar", () => options.ShowPosition, () => options.ShowPosition = !options.ShowPosition));
        items.Add(Toggle("Show play buttons", () => options.ShowControls, () => options.ShowControls = !options.ShowControls));
        items.Add(Toggle("Show full song names", () => options.FullNames, () => options.FullNames = !options.FullNames));

        var background = Menus.Submenu("Background transparency", "");
        foreach (var transparency in MiniPlayerOptions.Transparencies)
        {
            var value = transparency;
            var header = value == 0 ? "None (solid)" : $"{value * 100:0}%";
            var item = Menus.Item(header, Math.Abs(options.Transparency - value) < 0.001 ? Check : "", () =>
            {
                options.Transparency = value;
                foreach (var choice in background.Items.OfType<MenuItem>())
                {
                    SetTick(choice, choice.Tag is double tagged && Math.Abs(tagged - value) < 0.001);
                }
            });
            item.Tag = value;
            item.StaysOpenOnClick = true; // try one, then another, and see the mini player change
            background.Items.Add(item);
        }

        items.Add(background);
        items.Add(new Separator());
        items.Add(Menus.Item(switchHeader, switchGlyph, switchAction));
    }

    // A menu item that's ticked while its part is shown. Clicking it keeps the menu open and moves the tick.
    private static MenuItem Toggle(string header, Func<bool> isOn, Action toggle)
    {
        MenuItem? item = null;
        item = Menus.Item(header, isOn() ? Check : "", () =>
        {
            toggle();
            SetTick(item!, isOn());
        });
        item.StaysOpenOnClick = true;
        System.Windows.Automation.AutomationProperties.SetItemStatus(item, isOn() ? "shown" : "hidden");
        return item;
    }

    private static void SetTick(MenuItem item, bool on)
    {
        if (item.Icon is TextBlock icon)
        {
            icon.Text = on ? Check : "";
        }

        System.Windows.Automation.AutomationProperties.SetItemStatus(item, on ? "shown" : "hidden");
    }
}
