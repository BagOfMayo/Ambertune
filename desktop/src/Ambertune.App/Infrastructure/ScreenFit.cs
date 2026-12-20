using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Keeps a window that grows with its content (SizeToContent) on its monitor: never taller than the monitor's free
/// area (its content scrolls instead), and as it grows or shrinks it stays centred on Ambertune's window (or where the
/// user dragged it), moved up or down only as far as it takes to stay whole on the screen.
/// </summary>
internal static class ScreenFit
{
    private const double Margin = 20; // kept free above and below the window

    /// <summary>How far below the top of Ambertune's window a window kept by its top edge starts.</summary>
    public const double TopGap = 40;

    /// <param name="window">The window.</param>
    /// <param name="byTop">
    /// Keep its top edge in place instead of its middle (it grows downwards): it starts near the top of Ambertune's
    /// window rather than in its middle (Settings, whose sections fold out).
    /// </param>
    public static void Apply(Window window, bool byTop = false)
    {
        // Where the window's middle (or top edge) belongs: by its owner (Ambertune), or where the user dragged it.
        double? home = null;
        void Place(double height)
        {
            var area = WorkArea(window);
            window.MaxHeight = Math.Max(300, area.Height - 2 * Margin);
            var owner = window.Owner is { IsVisible: true } o ? o : null;
            var top = byTop
                ? home ?? (owner is not null ? owner.Top + TopGap : area.Top + Margin)
                : (home ?? (owner is not null ? owner.Top + owner.ActualHeight / 2 : area.Top + area.Height / 2)) - height / 2;
            window.Top = Fit(top, height, area);
        }

        window.SourceInitialized += (_, _) =>
        {
            window.MaxHeight = Math.Max(300, WorkArea(window).Height - 2 * Margin);

            // Only the end of a drag by its title bar (Windows' own message) makes a new home.
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool _) =>
            {
                if (message == WmExitSizeMove)
                {
                    home = byTop ? window.Top : window.Top + window.ActualHeight / 2;
                }

                return IntPtr.Zero;
            });
        };
        // WPF puts a window that sizes itself to its content in its starting place again once that size is known, which
        // would undo this: from when it's shown, the window is placed here only.
        window.Loaded += (_, _) => window.Dispatcher.BeginInvoke(() =>
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            Place(window.ActualHeight);
        }, System.Windows.Threading.DispatcherPriority.Background);
        window.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged && window.IsLoaded)
            {
                Place(e.NewSize.Height);
            }
        };
    }

    private const int WmExitSizeMove = 0x0232;

    /// <summary>A top edge that keeps a window of this height inside the area (with a margin), as near as can be to <paramref name="top"/>.</summary>
    internal static double Fit(double top, double height, Rect area)
    {
        var highest = area.Top + Margin;
        var lowest = area.Bottom - Margin - height;
        return lowest < highest ? highest : Math.Clamp(top, highest, lowest);
    }

    /// <summary>The free area (without the taskbar) of the monitor the window is on, in WPF units.</summary>
    public static Rect WorkArea(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (handle == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info))
        {
            return SystemParameters.WorkArea;
        }

        var work = new Rect(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
        if (PresentationSource.FromVisual(window)?.CompositionTarget is { } target)
        {
            work.Transform(target.TransformFromDevice); // pixels to WPF units (scaled displays)
        }

        return work;
    }

    private const int MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr handle, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
