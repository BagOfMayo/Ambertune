namespace Ambertune.Core.Pairing;

/// <summary>Whether Windows' firewall lets paired phones reach Ambertune on this PC.</summary>
public enum PhoneReach
{
    /// <summary>Allowed, or Windows hasn't asked yet (it asks when Ambertune first listens).</summary>
    Fine,

    /// <summary>Ambertune is blocked for the network this PC is on (someone pressed Cancel on Windows' question).</summary>
    Blocked,

    /// <summary>The PC's network is set to Public, where Ambertune isn't allowed (it usually is for Private only).</summary>
    PublicNetwork,
}

/// <summary>One of Windows' inbound firewall rules for Ambertune's program.</summary>
/// <param name="Allow">Allows (else blocks) connections.</param>
/// <param name="Profiles">The network kinds it covers: <see cref="FirewallState.Domain"/>, Private, Public (bits).</param>
public readonly record struct FirewallRule(bool Allow, int Profiles);

/// <summary>Works out <see cref="PhoneReach"/> from Ambertune's firewall rules and the network the PC is on.</summary>
public static class FirewallState
{
    public const int Domain = 1;
    public const int Private = 2;
    public const int Public = 4;

    /// <param name="rules">The enabled inbound rules for Ambertune's program.</param>
    /// <param name="current">The kinds of the networks the PC is on now (bits).</param>
    public static PhoneReach Evaluate(IReadOnlyCollection<FirewallRule> rules, int current)
    {
        // No rules yet: Windows asks the first time Ambertune listens.
        if (rules.Count == 0 || current == 0)
        {
            return PhoneReach.Fine;
        }
        var blocked = false;
        var publicOnly = false;
        foreach (var profile in new[] { Domain, Private, Public })
        {
            if ((current & profile) == 0)
            {
                continue;
            }
            // Windows: a block rule wins over an allow rule; no rule for this kind of network blocks too (without asking again).
            var block = rules.Any(r => !r.Allow && (r.Profiles & profile) != 0);
            var allow = rules.Any(r => r.Allow && (r.Profiles & profile) != 0);
            if (allow && !block)
            {
                return PhoneReach.Fine; // reachable on one of the networks the PC is on
            }
            // On a Public network, after Ambertune was allowed for Private ones: the network kind is what's wrong.
            if (profile == Public && rules.Any(r => r.Allow && (r.Profiles & Private) != 0))
            {
                publicOnly = true;
            }
            else
            {
                blocked = true;
            }
        }
        return blocked ? PhoneReach.Blocked : publicOnly ? PhoneReach.PublicNetwork : PhoneReach.Fine;
    }
}
