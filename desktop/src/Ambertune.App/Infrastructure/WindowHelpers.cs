using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Ambertune.App.Infrastructure;

internal static class WindowHelpers
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeBefore20H1 = 19;
    private const int WmNcActivate = 0x0086;

    /// <summary>
    /// Asks Windows 10 (20H1+) and 11 for a dark or a light title bar, to match the theme. With
    /// <paramref name="repaint"/>, an already open window's title bar is redrawn at once (Windows 10 otherwise waits
    /// until the window is activated again).
    /// </summary>
    public static void SetDarkTitleBar(Window window, bool dark, bool repaint)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return; // not shown yet: SourceInitialized applies it
        }

        try
        {
            var enabled = dark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return; // older Windows: keep the default title bar
        }

        if (repaint)
        {
            // Drawing the caption inactive and back (or the other way round) repaints it in the new colors.
            var active = window.IsActive;
            SendMessage(handle, WmNcActivate, active ? IntPtr.Zero : (IntPtr)1, IntPtr.Zero);
            SendMessage(handle, WmNcActivate, active ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
        }
    }

    public static T? FindAncestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match)
            {
                return match;
            }

            element = element is Visual or Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }

        return null;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
