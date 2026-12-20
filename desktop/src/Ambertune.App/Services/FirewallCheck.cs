using System.IO;
using Ambertune.Core;
using Ambertune.Core.Pairing;

namespace Ambertune.App.Services;

/// <summary>
/// Reads Windows' firewall rules for Ambertune's program (no administrator needed) to tell whether paired phones can
/// reach this PC. Anything unexpected counts as fine: the note it drives is only a hint.
/// </summary>
public static class FirewallCheck
{
    public static Task<PhoneReach> CheckAsync() => Task.Run(Check);

    public static PhoneReach Check()
    {
        try
        {
            var exe = Environment.ProcessPath;
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (exe is null || type is null)
            {
                return PhoneReach.Fine;
            }
            dynamic policy = Activator.CreateInstance(type)!;
            int current = policy.CurrentProfileTypes;
            var rules = new List<FirewallRule>();
            foreach (dynamic rule in policy.Rules)
            {
                string? app = rule.ApplicationName;
                // Inbound (1) and switched on, for this very program.
                if (app is null || (int)rule.Direction != 1 || !(bool)rule.Enabled || !SamePath(app, exe))
                {
                    continue;
                }
                rules.Add(new FirewallRule((int)rule.Action == 1, (int)rule.Profiles));
            }
            return FirewallState.Evaluate(rules, current);
        }
        catch (Exception ex)
        {
            Log.Info($"Couldn't read the firewall rules ({ex.Message}).");
            return PhoneReach.Fine;
        }
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(Environment.ExpandEnvironmentVariables(a)), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
