using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ambertune.Core.Settings;

namespace Ambertune.App.Controls;

/// <summary>
/// A box that takes a key combination: click it and press the keys (Ctrl, Alt or Win plus a key). Delete or Backspace
/// turns the shortcut off; Tab and Esc keep working as usual. Shows "Off" when there's none.
/// </summary>
public sealed class ShortcutBox : TextBox
{
    private Hotkey? _hotkey;
    private bool _isTaken;

    public ShortcutBox()
    {
        SetResourceReference(StyleProperty, "FieldBoxStyle");
        Height = 32;
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        IsUndoEnabled = false;
        ContextMenu = null;
        Cursor = Cursors.Hand;
        ToolTip = "Click, then press the keys (with Ctrl, Alt or Win). Delete turns it off.";
        InputMethod.SetIsInputMethodEnabled(this, false);
        Show();
        GotKeyboardFocus += (_, _) => Show();
        LostKeyboardFocus += (_, _) => Show();
    }

    /// <summary>The user chose other keys (or none).</summary>
    public event EventHandler? HotkeyChanged;

    /// <summary>The key combination; null: off.</summary>
    public Hotkey? Hotkey
    {
        get => _hotkey;
        set
        {
            _hotkey = value;
            Show();
        }
    }

    /// <summary>Another program has these keys: the box gets a red border.</summary>
    public bool IsTaken
    {
        get => _isTaken;
        set
        {
            _isTaken = value;
            if (value)
            {
                SetResourceReference(BorderBrushProperty, "ErrorBrush");
                BorderThickness = new Thickness(1);
            }
            else
            {
                ClearValue(BorderBrushProperty);
                ClearValue(BorderThicknessProperty);
            }
        }
    }

    /// <summary>What a key press does to the box (public for tests): true when it took the key.</summary>
    public bool TakeKey(Key key, ModifierKeys modifiers)
    {
        switch (key)
        {
            case Key.Tab or Key.Escape when modifiers == ModifierKeys.None:
                return false; // moving on, or Cancel
            case Key.Delete or Key.Back when modifiers == ModifierKeys.None:
                Set(null);
                return true;
            case Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
                or Key.System or Key.ImeProcessed or Key.DeadCharProcessed:
                Text = Prefix(modifiers) + "…"; // waiting for the key itself
                return true;
        }

        var hotkey = new Hotkey(modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Alt),
            modifiers.HasFlag(ModifierKeys.Shift), modifiers.HasFlag(ModifierKeys.Windows), key.ToString());
        if (!hotkey.IsAllowed)
        {
            Text = "Add Ctrl, Alt or Win";
            return true;
        }

        Set(hotkey);
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (TakeKey(key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
        else
        {
            base.OnPreviewKeyDown(e);
        }
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            Show(); // let go without a key: back to what's set
        }
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e) => e.Handled = true;

    private void Set(Hotkey? hotkey)
    {
        _hotkey = hotkey;
        Show();
        HotkeyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Show() => Text = _hotkey?.DisplayText ?? (IsKeyboardFocused ? "Press the keys…" : "Off");

    private static string Prefix(ModifierKeys modifiers) =>
        string.Concat(
            modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "",
            modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "",
            modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "",
            modifiers.HasFlag(ModifierKeys.Windows) ? "Win+" : "");
}
