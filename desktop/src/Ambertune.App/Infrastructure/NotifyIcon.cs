using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Ambertune.Core;

namespace Ambertune.App.Infrastructure;

/// <summary>What the tray icon needs from Windows (a fake one stands in for it in tests).</summary>
public interface INotifyIconHost : IDisposable
{
    /// <summary>A left click on the icon.</summary>
    event EventHandler? Clicked;

    /// <summary>A right click on the icon (or the menu key on it): the menu opens.</summary>
    event EventHandler? MenuRequested;

    bool IsShown { get; }

    void Show(string tooltip);

    void SetTooltip(string tooltip);

    /// <summary>A short message by the icon (Windows shows it as a notification).</summary>
    void ShowMessage(string title, string text);

    void Hide();

    /// <summary>Brings the icon's own (hidden) window to the front, so a menu opened for the icon closes when clicked away from.</summary>
    void TakeFocus();
}

/// <summary>
/// The icon in the notification area (by the clock), through Shell_NotifyIcon, with a hidden window for its messages.
/// It comes back when Explorer restarts.
/// </summary>
internal sealed class NotifyIcon : INotifyIconHost
{
    private const int CallbackMessage = 0x8000 + 77; // WM_APP + 77
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_SELECT = 0x0400;
    private const int NIN_KEYSELECT = 0x0401;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10, NIF_GUID = 0x20, NIF_SHOWTIP = 0x80;
    private const uint NIIF_USER = 4, NIIF_LARGE_ICON = 0x20;
    private const uint NOTIFYICON_VERSION_4 = 4;

    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private HwndSource? _window;
    private IntPtr _icon;
    private IntPtr _largeIcon;
    private string _tooltip = "Ambertune";

    /// <summary>
    /// The icon's fixed id (by Ambertune.exe's path and data folder). An Ambertune that was ended without closing
    /// (Task Manager, a debugger's Stop) leaves its icon behind until the mouse passes over it; with the same id, the
    /// next start takes that icon over instead of adding one more. Null: identified by the window (the id was refused).
    /// </summary>
    private Guid? _id = IconId();

    private static Guid IconId()
    {
        var key = $"{Environment.ProcessPath}|{Environment.GetEnvironmentVariable("AMBERTUNE_DATA_DIR")}".ToUpperInvariant();
        return new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
    }

    public event EventHandler? Clicked;

    public event EventHandler? MenuRequested;

    public bool IsShown { get; private set; }

    public void Show(string tooltip)
    {
        _tooltip = tooltip;
        if (IsShown)
        {
            return;
        }

        _window ??= CreateWindow();
        _icon = _icon != IntPtr.Zero ? _icon : LoadAppIcon(GetSystemMetrics(49 /* SM_CXSMICON */));
        IsShown = Add();
    }

    public void SetTooltip(string tooltip)
    {
        _tooltip = tooltip;
        if (IsShown)
        {
            var data = Data(NIF_TIP | NIF_SHOWTIP);
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
    }

    public void ShowMessage(string title, string text)
    {
        if (!IsShown)
        {
            return;
        }

        _largeIcon = _largeIcon != IntPtr.Zero ? _largeIcon : LoadAppIcon(GetSystemMetrics(11 /* SM_CXICON */));
        var data = Data(NIF_INFO);
        data.szInfoTitle = Clip(title, 63);
        data.szInfo = Clip(text, 255);
        data.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON;
        data.hBalloonIcon = _largeIcon;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void Hide()
    {
        if (IsShown)
        {
            var data = Data(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
        }

        IsShown = false;
    }

    public void TakeFocus()
    {
        if (_window is not null)
        {
            SetForegroundWindow(_window.Handle);
        }
    }

    public void Dispose()
    {
        Hide();
        _window?.Dispose();
        _window = null;
        foreach (var icon in new[] { _icon, _largeIcon })
        {
            if (icon != IntPtr.Zero && icon != _sharedIcon)
            {
                DestroyIcon(icon);
            }
        }

        _icon = _largeIcon = IntPtr.Zero;
    }

    private bool Add()
    {
        if (_id is not null)
        {
            // A left-behind icon with this id (from an Ambertune that was ended) goes first; none: nothing happens.
            var old = Data(0);
            Shell_NotifyIcon(NIM_DELETE, ref old);
        }

        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        var added = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!added && _id is not null)
        {
            Log.Warn("The notification area icon's id was refused; it's added by its window instead.");
            _id = null;
            data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
            added = Shell_NotifyIcon(NIM_ADD, ref data);
        }

        if (!added)
        {
            Log.Warn("The notification area icon couldn't be added.");
            return false;
        }

        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
        return true;
    }

    private HwndSource CreateWindow()
    {
        // A message-only window isn't enough: TaskbarCreated (Explorer restarted) goes to top-level windows only.
        var source = new HwndSource(new HwndSourceParameters("Ambertune notification icon") { Width = 0, Height = 0, WindowStyle = 0 });
        source.AddHook(OnMessage);
        return source;
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            switch (unchecked((int)(lParam.ToInt64() & 0xFFFF)))
            {
                case NIN_SELECT: // (with version 4, a left click arrives as NIN_SELECT, a right click as WM_CONTEXTMENU)
                case NIN_KEYSELECT:
                    Clicked?.Invoke(this, EventArgs.Empty);
                    break;
                case WM_CONTEXTMENU:
                    MenuRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }

            handled = true;
        }
        else if (msg == _taskbarCreated && IsShown)
        {
            IsShown = Add(); // Explorer restarted: the icon is put back
        }

        return IntPtr.Zero;
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window?.Handle ?? IntPtr.Zero,
        uID = 1,
        uFlags = _id is null ? flags : flags | NIF_GUID,
        guidItem = _id ?? Guid.Empty,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Clip(_tooltip, 127),
        szInfo = "",
        szInfoTitle = "",
    };

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // Ambertune.exe's own icon (the logo) at the size asked for; Windows' default program icon if it can't be read.
    private static readonly IntPtr _sharedIcon = LoadIcon(IntPtr.Zero, (IntPtr)32512 /* IDI_APPLICATION */);

    private static IntPtr LoadAppIcon(int size)
    {
        var icons = new IntPtr[1];
        if (Environment.ProcessPath is { } exe && PrivateExtractIcons(exe, 0, size, size, icons, IntPtr.Zero, 1, 0) == 1 && icons[0] != IntPtr.Zero)
        {
            return icons[0];
        }

        return _sharedIcon; // (shared: never destroyed)
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, IntPtr ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
