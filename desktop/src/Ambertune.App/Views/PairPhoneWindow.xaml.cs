using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Pairing;
using QRCoder;

namespace Ambertune.App.Views;

/// <summary>
/// Pairing a phone: a QR code for the phone to scan (this PC's addresses, port, a one-time code and its certificate's
/// fingerprint), the address and code to type instead, and what happened.
/// </summary>
public partial class PairPhoneWindow : Window
{
    private readonly PhoneLink _link;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _expiresUtc;

    private PairPhoneWindow(Window? owner, PhoneLink link)
    {
        InitializeComponent();
        Owner = owner;
        _link = link;
        _link.Paired += OnPaired;
        _timer.Tick += (_, _) => ShowExpiry();
        Loaded += (_, _) => NewCode();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _link.Paired -= OnPaired;
            _link.EndPairing();
        };
        DialogBackdrop.Blur(this);
    }

    public static void Show(Window? owner, PhoneLink link) => new PairPhoneWindow(owner, link).ShowDialog();

    /// <summary>The QR code as a picture (black on white).</summary>
    public static BitmapImage QrPicture(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void NewCode()
    {
        try
        {
            var (session, qr) = _link.BeginPairing();
            QrImage.Source = QrPicture(qr);
            var addresses = PairingServer.LocalAddresses();
            var port = _link.Port == PairingProtocol.DefaultPort ? "" : $":{_link.Port}";
            AddressText.Text = addresses.Count == 0 ? "This PC isn't on a network" : addresses[0] + port;
            AddressText.ToolTip = addresses.Count > 1 ? "Its other addresses: " + string.Join(", ", addresses.Skip(1)) : null;
            CodeText.Text = PairingProtocol.ShowCode(session.Code);
            _expiresUtc = session.ExpiresUtc;
            StatusText.Text = addresses.Count == 0
                ? "This PC isn't connected to a network. Connect it to the same Wi-Fi as your phone, then choose New code."
                : "Waiting for your phone…";
            ShowExpiry();
            _timer.Start();
        }
        catch (Exception ex)
        {
            Ambertune.Core.Log.Error("Pairing couldn't start.", ex);
            StatusText.Text = "Pairing couldn't start: " + ex.Message;
        }
    }

    private void ShowExpiry()
    {
        var left = _expiresUtc - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            _timer.Stop();
            ExpiryText.Text = "This code has run out. Choose New code for another one.";
            return;
        }

        ExpiryText.Text = $"The code works once, for {(left.TotalMinutes >= 1 ? $"{(int)Math.Ceiling(left.TotalMinutes)} more min" : $"{(int)left.TotalSeconds} more s")}.";
    }

    private void OnPaired(object? sender, TrustedPhone phone)
    {
        _timer.Stop();
        ExpiryText.Text = "";
        StatusText.Text = $"Paired with {phone.Name}. You can close this window; the phone is in Settings › Your phone.";
        CloseButton.Focus();
    }

    private void OnNewCode(object sender, RoutedEventArgs e) => NewCode();

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
