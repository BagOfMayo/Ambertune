using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// What a dialog (Settings, Restore, song info…) does to the windows behind it: it blurs the window it belongs to a
/// little while it's open, and some dialogs close, as Cancel does, when Ambertune behind them is clicked.
/// </summary>
public static class DialogBackdrop
{
    /// <summary>How blurred the window behind a dialog is.</summary>
    public const double BlurRadius = 6;

    private const int WmSetCursor = 0x0020;
    private const short HtError = -2;
    private static readonly Duration BlurIn = TimeSpan.FromMilliseconds(150);

    /// <summary>Blurs the dialog's owner window while the dialog is open.</summary>
    public static void Blur(Window dialog)
    {
        dialog.Loaded += (_, _) =>
        {
            if (dialog.Owner?.Content is not UIElement behind || behind.Effect is BlurEffect)
            {
                return; // no window behind it, or one blurred already
            }

            var before = behind.Effect;
            var blur = new BlurEffect { Radius = 0, RenderingBias = RenderingBias.Performance };
            behind.Effect = blur;
            blur.BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(0, BlurRadius, BlurIn));
            dialog.Closed += (_, _) =>
            {
                if (behind.Effect == blur)
                {
                    behind.Effect = before;
                }
            };
        };
    }

    /// <summary>
    /// A click on any Ambertune window behind the dialog (its owner, and the owner's owner…) calls
    /// <paramref name="close"/>. Not while the dialog has a question of its own open: it's disabled then.
    /// </summary>
    public static void CloseOnClickOutside(Window dialog, Action close)
    {
        // The windows behind a dialog are disabled. Windows tells a disabled window about a click with WM_SETCURSOR:
        // hit test HTERROR, the button in the high word.
        dialog.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(dialog).Handle;
            for (var owner = dialog.Owner; owner is not null; owner = owner.Owner)
            {
                if (PresentationSource.FromVisual(owner) is not HwndSource source)
                {
                    continue;
                }

                HwndSourceHook hook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg != WmSetCursor || (short)(lParam.ToInt64() & 0xFFFF) != HtError)
                    {
                        return IntPtr.Zero;
                    }

                    var button = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
                    // Only a press (left, right or middle).
                    if (button is 0x0201 or 0x0204 or 0x0207 && IsWindowEnabled(handle) && dialog.IsVisible)
                    {
                        handled = true; // no beep
                        dialog.Dispatcher.BeginInvoke(() =>
                        {
                            if (dialog.IsVisible)
                            {
                                close();
                            }
                        });
                    }

                    return IntPtr.Zero;
                };
                source.AddHook(hook);
                dialog.Closed += (_, _) => source.RemoveHook(hook);
            }
        };
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);
}
