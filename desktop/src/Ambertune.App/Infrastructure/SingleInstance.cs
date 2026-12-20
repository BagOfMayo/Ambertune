using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// One Ambertune at a time for a data folder: starting it again brings the open one to the front instead (as the full
/// window). If the open one is just closing, the new start waits for it and then opens. An Ambertune with a data folder
/// of its own (tests) runs next to it.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const int AnyProcess = -1; // ASFW_ANY

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly EventWaitHandle _shown;
    private readonly RegisteredWaitHandle _wait;
    private volatile bool _closing;

    private SingleInstance(Mutex mutex, EventWaitHandle show, EventWaitHandle shown)
    {
        _mutex = mutex;
        _show = show;
        _shown = shown;
        _show.Reset(); // a request left from before this started
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => OnShowRequest(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Another start asks this Ambertune to come to the front (on a pool thread); call <see cref="Shown"/> when it has.</summary>
    public Action? ShowRequested { get; set; }

    /// <summary>
    /// Makes this the Ambertune for <paramref name="dataDirectory"/>. Null when another one has it: that one was asked to
    /// come to the front, and this start should end.
    /// </summary>
    public static SingleInstance? Start(string dataDirectory, TimeSpan wait)
    {
        var name = @"Local\Ambertune-" + Key(dataDirectory);
        var mutex = new Mutex(false, name);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show");
        var shown = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-shown");
        if (Take(mutex) || Ask(mutex, show, shown, wait))
        {
            return new SingleInstance(mutex, show, shown);
        }

        mutex.Dispose();
        show.Dispose();
        shown.Dispose();
        return null;
    }

    /// <summary>This Ambertune came to the front (the start that asked can end).</summary>
    public void Shown() => _shown.Set();

    /// <summary>Ambertune is closing: a new start waits until it's done, then opens.</summary>
    public void Closing() => _closing = true;

    public void Dispose()
    {
        _closing = true;
        _wait.Unregister(null);
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not held by this thread.
        }

        _mutex.Dispose();
        _show.Dispose();
        _shown.Dispose();
    }

    private static bool Take(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            return true; // the last Ambertune ended without letting go (it crashed): the data folder is free
        }
    }

    // Asks the open Ambertune to come to the front; true when it was closing instead and this start has the data folder now.
    private static bool Ask(Mutex mutex, EventWaitHandle show, EventWaitHandle shown, TimeSpan wait)
    {
        AllowSetForegroundWindow(AnyProcess); // this start may take the front, so it lets the open one do it
        shown.Reset();
        show.Set();
        try
        {
            return WaitHandle.WaitAny([shown, mutex], wait) == 1;
        }
        catch (AbandonedMutexException ex) when (ex.MutexIndex == 1)
        {
            return true;
        }
    }

    private void OnShowRequest()
    {
        if (_closing)
        {
            return; // no answer: the new start waits for this one to end
        }

        if (ShowRequested is { } show)
        {
            show();
        }
        else
        {
            _shown.Set(); // still starting: its window comes up by itself
        }
    }

    // The same name for the same folder, however it's written.
    private static string Key(string dataDirectory)
    {
        var full = Path.GetFullPath(dataDirectory).TrimEnd('\\', '/').ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16];
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
