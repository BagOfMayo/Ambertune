using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Controls;

namespace Ambertune.App.Infrastructure;

/// <summary>Builds context-menu items in code (menus are created per right-click, so they always match the selection).</summary>
internal static class Menus
{
    public static MenuItem Item(string header, string glyph, Action action) => Item(header, Icon(glyph), action);

    /// <summary>A menu item with an icon of its own (<see cref="CrossedIcon"/>).</summary>
    public static MenuItem Item(string header, FrameworkElement icon, Action action) => ClosesMenu(new MenuItem
    {
        Header = header,
        Command = new RelayCommand(action),
        Icon = icon,
    });

    public static MenuItem Item(string header, string glyph, ICommand command, object? parameter) => ClosesMenu(new MenuItem
    {
        Header = header,
        Command = command,
        CommandParameter = parameter,
        Icon = Icon(glyph),
    });

    /// <summary>A menu item that opens a submenu on hover.</summary>
    public static MenuItem Submenu(string header, string glyph) => new()
    {
        Header = header,
        Icon = Icon(glyph),
    };

    /// <summary>
    /// A profile's "Change picture" submenu, laid out like the covers' "Set cover" one: Choose image… (a picture
    /// file), Paste image (greyed out unless the clipboard holds a picture) and, when the profile has a picture, Remove
    /// picture (back to its initial on its colour). The same in the sidebar's profile menu and the profiles window's.
    /// </summary>
    public static MenuItem ProfilePictureSubmenu(ICommand choose, ICommand paste, ICommand? remove)
    {
        var menu = Submenu("Change picture", "\uEB9F");
        menu.Items.Add(Item("Choose image…", "\uED25", choose, null));
        menu.Items.Add(Item("Paste image", "\uE77F", paste, null));
        if (remove is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Remove picture", "\uE7A7", remove, null));
        }

        return menu;
    }

    /// <summary>Opens a menu just below a button (header buttons that offer a few choices).</summary>
    public static void OpenBelow(FrameworkElement anchor, Action<ItemCollection> fill)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom, VerticalOffset = 4 };
        fill(menu.Items);
        menu.IsOpen = true;
    }

    // Choosing an item closes its menu before the item's command runs. WPF has usually closed it by then, but a menu
    // that opened without taking the keyboard focus (opened through UI Automation, say) stayed open after an item that
    // shows no window of its own (Remove picture), holding the mouse, and its window wouldn't close until it did.
    private static MenuItem ClosesMenu(MenuItem item)
    {
        item.Click += (_, _) =>
        {
            if (item.StaysOpenOnClick)
            {
                return;
            }

            var owner = ItemsControl.ItemsControlFromItemContainer(item);
            while (owner is MenuItem parent)
            {
                owner = ItemsControl.ItemsControlFromItemContainer(parent);
            }

            if (owner is ContextMenu { IsOpen: true } menu)
            {
                menu.IsOpen = false;
            }
        };
        return item;
    }

    /// <summary>Opens a menu just above a button (one at the bottom of the window).</summary>
    public static void OpenAbove(FrameworkElement anchor, Action<ItemCollection> fill)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Top, VerticalOffset = -4 };
        fill(menu.Items);
        menu.IsOpen = true;
    }

    /// <summary>Menu headers treat "_" as an access-key marker; double it so user text (playlist names) shows as typed.</summary>
    public static string Escape(string text) => text.Replace("_", "__", StringComparison.Ordinal);

    /// <summary>A glyph with a slash through it: the crossed eye of Hide song (see <see cref="CrossedGlyph"/>).</summary>
    public static CrossedGlyph CrossedIcon(string glyph) => new()
    {
        Glyph = glyph,
        FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
    };

    public static TextBlock Icon(string glyph) => new()
    {
        Text = glyph,
        FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
    };
}
