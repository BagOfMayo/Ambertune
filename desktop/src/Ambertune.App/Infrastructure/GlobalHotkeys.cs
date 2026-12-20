using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Ambertune.App.Services;
using Ambertune.App.ViewModels;
using Ambertune.Core;
using Ambertune.Core.Settings;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Global shortcuts: key combinations registered with Windows (RegisterHotKey) on the main window, so they work from any
/// app, also while Ambertune is in the background, minimized or showing the mini player. A combination another program
/// already registered can't be used; <see cref="Failed"/> says which.
/// </summary>
public sealed class GlobalHotkeys
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    private readonly AppSettings _settings;
    private readonly NowPlayingViewModel _nowPlaying;
    private readonly LikeActions _likes;
    private readonly Dictionary<int, GlobalAction> _registered = [];
    private readonly HashSet<GlobalAction> _failed = [];
    private HwndSource? _source;
    private bool _suspended;

    public GlobalHotkeys(AppSettings settings, NowPlayingViewModel nowPlaying, LikeActions likes)
    {
        _settings = settings;
        _nowPlaying = nowPlaying;
        _likes = likes;
        Instance = this;
    }

    /// <summary>The app's one instance (for the Settings window).</summary>
    public static GlobalHotkeys? Instance { get; private set; }

    /// <summary>The shortcuts were registered again (the Shortcuts page shows them).</summary>
    public event EventHandler? Changed;

    /// <summary>Shortcuts that couldn't be registered (another program uses those keys).</summary>
    public IReadOnlySet<GlobalAction> Failed => _failed;

    /// <summary>Registers the shortcuts on <paramref name="window"/> (once its handle exists).</summary>
    public void Attach(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(OnMessage);
        Apply();
    }

    /// <summary>Registers the shortcuts as the settings have them now (after Settings is saved, or a restore).</summary>
    public void Apply()
    {
        UnregisterAll();
        _failed.Clear();
        if (_source is null || _suspended)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        var id = 1;
        foreach (var (action, hotkey) in GlobalShortcuts.All(_settings))
        {
            if (hotkey is null)
            {
                continue;
            }

            if (TryRegister(_source.Handle, id, hotkey))
            {
                _registered[id++] = action;
            }
            else
            {
                _failed.Add(action);
                Log.Info($"The global shortcut {hotkey} ({action}) is taken by another program.");
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Lets the keys go while the user types new ones in Settings (a registered combination never reaches a box).</summary>
    public void Suspend()
    {
        _suspended = true;
        UnregisterAll();
    }

    /// <summary>After Settings: registered again, as the settings have them now.</summary>
    public void Resume()
    {
        _suspended = false;
        Apply();
    }

    /// <summary>Whether Windows would give these keys to Ambertune now (nothing else has them).</summary>
    public bool IsFree(Hotkey hotkey)
    {
        if (_source is null)
        {
            return true;
        }

        const int probe = 0xBFFF;
        if (!TryRegister(_source.Handle, probe, hotkey))
        {
            return false;
        }

        UnregisterHotKey(_source.Handle, probe);
        return true;
    }

    /// <summary>Does what a shortcut does (also used by tests).</summary>
    public void Run(GlobalAction action)
    {
        var player = _nowPlaying.Player;
        switch (action)
        {
            case GlobalAction.PlayPause:
                Execute(_nowPlaying.PlayPauseCommand);
                break;
            case GlobalAction.Next:
                Execute(_nowPlaying.NextCommand);
                break;
            case GlobalAction.Previous:
                Execute(_nowPlaying.PreviousCommand);
                break;
            case GlobalAction.VolumeUp:
                player.IsMuted = false;
                player.Volume = Math.Min(1, Math.Round(player.Volume + 0.05, 2));
                break;
            case GlobalAction.VolumeDown:
                player.Volume = Math.Max(0, Math.Round(player.Volume - 0.05, 2));
                break;
            case GlobalAction.Like when player.CurrentTrack is { } track:
                _likes.Toggle(track);
                break;
        }
    }

    private static void Execute(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _registered.TryGetValue(wParam.ToInt32(), out var action))
        {
            handled = true;
            Run(action);
        }

        return IntPtr.Zero;
    }

    private static bool TryRegister(IntPtr handle, int id, Hotkey hotkey)
    {
        if (!Enum.TryParse<Key>(hotkey.Key, out var key) || KeyInterop.VirtualKeyFromKey(key) is var vk && vk == 0)
        {
            return false;
        }

        var modifiers = ModNoRepeat | (hotkey.Ctrl ? ModControl : 0) | (hotkey.Alt ? ModAlt : 0) | (hotkey.Shift ? ModShift : 0) | (hotkey.Win ? ModWin : 0);
        return RegisterHotKey(handle, id, modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
    }

    private void UnregisterAll()
    {
        if (_source is not null)
        {
            foreach (var id in _registered.Keys)
            {
                UnregisterHotKey(_source.Handle, id);
            }
        }

        _registered.Clear();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
