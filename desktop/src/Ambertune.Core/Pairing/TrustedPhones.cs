using System.Text.Json;

namespace Ambertune.Core.Pairing;

/// <summary>A phone paired with this PC. Only the SHA-256 of its token is kept.</summary>
public sealed record TrustedPhone(string Id, string Name, string TokenHash, DateTime PairedUtc, DateTime? LastSeenUtc = null);

/// <summary>The phones paired with this PC (<c>pairing\phones.json</c> in the data folder; every profile shares them).</summary>
public sealed class TrustedPhones
{
    private readonly string _file;
    private readonly object _gate = new();
    private List<TrustedPhone> _phones;

    public TrustedPhones(string folder)
    {
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "phones.json");
        _phones = Read();
    }

    /// <summary>Something changed: a phone paired, was removed, or was seen.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<TrustedPhone> All
    {
        get { lock (_gate) { return _phones.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
    }

    /// <summary>Adds a phone, or pairs it again with a new token.</summary>
    public void Add(string id, string name, string token, DateTime nowUtc)
    {
        lock (_gate)
        {
            _phones.RemoveAll(p => p.Id == id);
            _phones.Add(new TrustedPhone(id, Clean(name), PairingProtocol.TokenHash(token), nowUtc));
            Write();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The phone, when its token is right (and it's seen now); null for an unknown phone or a wrong token.</summary>
    public TrustedPhone? Check(string id, string token, DateTime nowUtc)
    {
        TrustedPhone? seen;
        lock (_gate)
        {
            var index = _phones.FindIndex(p => p.Id == id);
            if (index < 0 || !PairingProtocol.Same(_phones[index].TokenHash, PairingProtocol.TokenHash(token)))
            {
                return null;
            }

            seen = _phones[index] = _phones[index] with { LastSeenUtc = nowUtc };
            Write();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return seen;
    }

    public bool Remove(string id)
    {
        bool removed;
        lock (_gate)
        {
            removed = _phones.RemoveAll(p => p.Id == id) > 0;
            if (removed)
            {
                Write();
            }
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    private static string Clean(string name)
    {
        var trimmed = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return trimmed.Length == 0 ? "Phone" : trimmed.Length > 60 ? trimmed[..60] : trimmed;
    }

    private List<TrustedPhone> Read()
    {
        try
        {
            return File.Exists(_file) ? JsonSerializer.Deserialize<List<TrustedPhone>>(File.ReadAllText(_file)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Log.Warn("The list of paired phones couldn't be read.", ex);
            return [];
        }
    }

    private void Write()
    {
        var temporary = _file + ".partial";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_phones));
        File.Move(temporary, _file, overwrite: true);
    }
}
