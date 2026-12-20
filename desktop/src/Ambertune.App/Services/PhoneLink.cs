using System.IO;
using System.Windows;
using Ambertune.App.Views;
using Ambertune.Core;
using Ambertune.Core.Backup;
using Ambertune.Core.Pairing;

namespace Ambertune.App.Services;

/// <summary>
/// Ambertune on phones paired with this PC: the list, and the listener they connect to. It listens only while a pairing
/// code is shown or there are paired phones (and Windows may ask, the first time, whether Ambertune may use networks).
/// </summary>
public sealed class PhoneLink : IDisposable
{
    private readonly string _folder;
    private readonly LibraryBackup? _backup;
    private readonly BackupActions? _actions;
    private PhoneTransferWindow? _transferWindow;
    private PcIdentity? _pc;
    private TrustedPhones? _phones;
    private PairingServer? _server;
    private bool _pairing;

    public PhoneLink(AppPaths paths, LibraryBackup? backup = null, BackupActions? actions = null)
    {
        _backup = backup;
        _actions = actions;
        _folder = Path.Combine(paths.DataDirectory, "pairing");
        Instance = this;
    }

    public static PhoneLink? Instance { get; private set; }

    /// <summary>The paired phones changed (paired, removed, connected); raised on the UI thread.</summary>
    public event EventHandler? Changed;

    /// <summary>A phone paired; raised on the UI thread.</summary>
    public event EventHandler<TrustedPhone>? Paired;

    public IReadOnlyList<TrustedPhone> Phones => HasPhonesFile ? Load().Phones.All : [];

    public int Port => _server?.Port ?? 0;

    private bool HasPhonesFile => _phones is not null || File.Exists(Path.Combine(_folder, "phones.json"));

    /// <summary>At start: listens when phones are paired, so they can reach this PC.</summary>
    public void StartIfPaired()
    {
        try
        {
            if (Phones.Count > 0)
            {
                Server().Start();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Listening for paired phones failed.", ex);
        }
    }

    /// <summary>Shows a new pairing code (listening from now on).</summary>
    public (PairingSession Session, string QrText) BeginPairing()
    {
        var server = Server();
        server.Start();
        _pairing = true;
        var session = server.StartPairing();
        return (session, server.QrText(session));
    }

    /// <summary>The pairing window closed: the code stops working; with no phones paired, the listening stops.</summary>
    public void EndPairing()
    {
        _pairing = false;
        _server?.StopPairing();
        StopIfUnused();
    }

    /// <summary>Stops the send with a phone going on.</summary>
    public void CancelTransfer() => _server?.CancelTransfer();

    public void Remove(TrustedPhone phone)
    {
        Load().Phones.Remove(phone.Id);
        Log.Info($"A phone was unpaired (\"{phone.Name}\").");
        StopIfUnused();
    }

    public void Dispose()
    {
        try
        {
            // Off the window's thread (which waits here), and never longer than a few seconds: closing or switching
            // profile must not hang on it.
            if (_server is { } server && !Task.Run(server.StopAsync).Wait(TimeSpan.FromSeconds(5)))
            {
                Log.Warn("The phone listener didn't stop in time; Ambertune closes anyway.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Stopping the phone listener failed.", ex);
        }
    }

    private void StopIfUnused()
    {
        if (!_pairing && _server is { IsRunning: true } && Load().Phones.All.Count == 0)
        {
            _ = _server.StopAsync();
        }
    }

    private (PcIdentity Pc, TrustedPhones Phones) Load()
    {
        if (_pc is null || _phones is null)
        {
            _pc = PcIdentity.LoadOrCreate(_folder);
            _phones = new TrustedPhones(_folder);
            _phones.Changed += (_, _) => OnUi(() => Changed?.Invoke(this, EventArgs.Empty));
        }

        return (_pc, _phones);
    }

    private PairingServer Server()
    {
        if (_server is null)
        {
            var (pc, phones) = Load();
            _server = new PairingServer(pc, phones);
            _server.Paired += (_, e) => OnUi(() => Paired?.Invoke(this, e.Phone));
            if (_backup is not null && _actions is not null)
            {
                _server.Transfers = new AppTransferHost(_backup, _actions);
                _server.IncomingFolder = Path.Combine(_folder, "incoming");
                _server.TransferChanged += (_, status) => OnUi(() => TransferWindow().ShowStatus(status));
                _server.TransferEnded += (_, end) => OnUi(() => TransferWindow().ShowEnd(end));
            }
        }

        return _server;
    }

    // The window showing a send (made when one starts; the same one again until it's closed).
    private PhoneTransferWindow TransferWindow()
    {
        if (_transferWindow is null)
        {
            _transferWindow = new PhoneTransferWindow(Application.Current?.MainWindow, this);
            _transferWindow.Closed += (_, _) => _transferWindow = null;
            _transferWindow.Show();
        }

        return _transferWindow;
    }

    // Sends work with Ambertune's library, on the UI thread (as the restore window does).
    private sealed class AppTransferHost(LibraryBackup backup, BackupActions actions) : ITransferHost
    {
        public Task<IReadOnlyList<(string Path, string? Hash, long Size, string File)>?> SongFilesAsync() => OnUiAsync(backup.SongFilesAsync);

        public Task WritePackageAsync(string path, CancellationToken cancellationToken) =>
            OnUiAsync(() => backup.CreateAsync(path, includeSongs: false, cancellationToken: cancellationToken));

        public Task<RestoreResult> ReceiveAsync(string packagePath, IReadOnlyDictionary<string, string> songFiles, TransferOptions options,
            IProgress<BackupProgress>? progress, CancellationToken cancellationToken) =>
            OnUiAsync(() => actions.RestoreAsync(packagePath, options.ToRestore(null), progress, null, cancellationToken, songFiles));

        private static Task<T> OnUiAsync<T>(Func<Task<T>> work) =>
            Application.Current?.Dispatcher is { } dispatcher ? dispatcher.InvokeAsync(work).Task.Unwrap() : work();
    }

    private static void OnUi(Action action) => Application.Current?.Dispatcher.BeginInvoke(action);
}
