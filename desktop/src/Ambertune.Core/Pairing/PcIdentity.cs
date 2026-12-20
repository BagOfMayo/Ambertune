using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Ambertune.Core.Pairing;

/// <summary>
/// This PC as phones know it: an id, a name, and the certificate its connections are encrypted with (made once, kept in
/// the data folder's <c>pairing</c> folder, so a paired phone recognises it every time).
/// </summary>
public sealed class PcIdentity
{
    private PcIdentity(string id, string name, X509Certificate2 certificate)
    {
        Id = id;
        Name = name;
        Certificate = certificate;
        Fingerprint = PairingProtocol.Fingerprint(certificate.RawData);
    }

    public string Id { get; }

    /// <summary>The PC's name, as Windows calls it.</summary>
    public string Name { get; }

    public X509Certificate2 Certificate { get; }

    public string Fingerprint { get; }

    /// <summary>The identity kept in <paramref name="folder"/>, made the first time.</summary>
    public static PcIdentity LoadOrCreate(string folder, string? name = null)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "pc.json");
        Stored? stored = null;
        if (File.Exists(file))
        {
            try
            {
                stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(file));
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                Log.Warn("The PC's pairing identity couldn't be read; a new one is made (phones need pairing again).", ex);
            }
        }

        if (stored is null || string.IsNullOrEmpty(stored.Id) || string.IsNullOrEmpty(stored.Certificate))
        {
            stored = new Stored(Guid.NewGuid().ToString(), Convert.ToBase64String(NewCertificate()));
            var temporary = file + ".partial";
            File.WriteAllText(temporary, JsonSerializer.Serialize(stored));
            File.Move(temporary, file, overwrite: true);
        }

        // Not an ephemeral key: Windows' TLS needs the key where it can find it.
        var certificate = X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(stored.Certificate), null, X509KeyStorageFlags.UserKeySet);
        return new PcIdentity(stored.Id, name ?? Environment.MachineName, certificate);
    }

    private static byte[] NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Ambertune", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(30));
        return certificate.Export(X509ContentType.Pkcs12);
    }

    private sealed record Stored(string Id, string Certificate);
}
