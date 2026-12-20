using System.Security.Cryptography;
using System.Text;

namespace Ambertune.Core.Pairing;

/// <summary>
/// How Ambertune on the PC and Ambertune on a phone pair and recognise each other, over the home Wi-Fi only (no cloud,
/// no accounts). The phone app (android/.../pairing/PairingProtocol.kt) does exactly the same.
/// </summary>
/// <remarks>
/// <para>The PC shows a QR code (<see cref="QrText"/>): its addresses, its port, a one-time code and its certificate's
/// fingerprint. The phone connects with TLS and checks the certificate against the fingerprint. Typed by hand instead,
/// there's no fingerprint, so both sides prove they know the code for the certificate the phone saw
/// (<see cref="PhoneProof"/>, <see cref="PcProof"/>): someone in between, with a certificate of their own, can't.</para>
/// <para>Pairing gives the phone a secret token; the PC keeps only its SHA-256. Later the phone checks the PC's
/// certificate and shows the token (<c>hello</c>), so each side knows it's talking to the one it paired with.</para>
/// <para>Messages are single lines of JSON, one question and one answer per connection.</para>
/// </remarks>
public static class PairingProtocol
{
    public const int Version = 1;
    public const int DefaultPort = 47321;
    public const int DiscoveryPort = 47322;

    /// <summary>How long a pairing code works (and it works once).</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);

    /// <summary>Wrong codes allowed before the code stops working.</summary>
    public const int WrongCodesAllowed = 5;

    /// <summary>The longest message line read.</summary>
    public const int MaxLine = 16 * 1024;

    /// <summary>The code's letters: no I, O, 0 or 1, which are easy to mix up.</summary>
    public const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>A new one-time code: 16 of <see cref="CodeAlphabet"/> (80 bits).</summary>
    public static string NewCode() => string.Concat(Enumerable.Range(0, 16).Select(_ => CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)]));

    /// <summary>The code as shown, in groups of four: ABCD-EFGH-JKLM-NPQR.</summary>
    public static string ShowCode(string code) => string.Join("-", code.Chunk(4).Select(c => new string(c)));

    /// <summary>A code as typed: capitals, without spaces or dashes.</summary>
    public static string NormalizeCode(string typed) =>
        new(typed.ToUpperInvariant().Where(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9').ToArray());

    /// <summary>A new secret token for a phone (32 random bytes, base64url).</summary>
    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>What the PC keeps of a token.</summary>
    public static string TokenHash(string token) => Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>A certificate's fingerprint: SHA-256 of its DER bytes, base64url.</summary>
    public static string Fingerprint(byte[] certificateDer) => Base64Url(SHA256.HashData(certificateDer));

    /// <summary>The phone's proof that it knows the code, for the certificate it saw.</summary>
    public static string PhoneProof(string code, string fingerprint, string phoneId) =>
        Hmac(code, $"ambertune-pair-v1|phone|{fingerprint}|{phoneId}");

    /// <summary>The PC's proof that it knows the code too, binding the token it gives.</summary>
    public static string PcProof(string code, string fingerprint, string phoneId, string token) =>
        Hmac(code, $"ambertune-pair-v1|pc|{fingerprint}|{phoneId}|{token}");

    /// <summary>Whether two proofs are the same (in constant time).</summary>
    public static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>The QR code's text: <c>ambertune:pair?v=1&amp;a=ADDRESSES&amp;p=PORT&amp;c=CODE&amp;f=FINGERPRINT&amp;n=NAME</c>.</summary>
    public static string QrText(IEnumerable<string> addresses, int port, string code, string fingerprint, string pcName) =>
        $"ambertune:pair?v={Version}&a={Uri.EscapeDataString(string.Join(",", addresses))}&p={port}&c={code}&f={fingerprint}&n={Uri.EscapeDataString(pcName)}";

    private static string Hmac(string code, string message) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(NormalizeCode(code)), Encoding.UTF8.GetBytes(message)));

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
