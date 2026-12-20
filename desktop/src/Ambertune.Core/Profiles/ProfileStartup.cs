namespace Ambertune.Core.Profiles;

/// <summary>What Ambertune opens when it starts.</summary>
public static class ProfileStartup
{
    /// <summary>Environment variable naming the profile to open; starting with --profile NAME does the same.</summary>
    public const string ProfileVariable = "AMBERTUNE_PROFILE";

    /// <summary>Starting with this shows the profiles to choose from first.</summary>
    public const string ChooseArgument = "--choose-profile";

    /// <summary>The profile asked for with --profile NAME (or --profile=NAME), or else in AMBERTUNE_PROFILE; null when none.</summary>
    public static string? Asked(IReadOnlyList<string> args, string? variable)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], "--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Count)
            {
                return NullIfBlank(args[i + 1]);
            }

            if (args[i].StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
            {
                return NullIfBlank(args[i]["--profile=".Length..]);
            }
        }

        return NullIfBlank(variable);
    }

    /// <summary>Ambertune was started with --choose-profile.</summary>
    public static bool WantsPicker(IReadOnlyList<string> args) =>
        args.Any(a => string.Equals(a, ChooseArgument, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What opens: the profile asked for (made when there's none by that name); or the profiles to choose from, when
    /// there's none yet and when <paramref name="choose"/> is set; or else the profile opened last.
    /// </summary>
    public static StartPlan Plan(ProfileStore store, string? asked, bool choose, DateTime nowUtc)
    {
        if (asked is not null)
        {
            return new StartPlan(store.Find(asked) ?? store.Create(asked, nowUtc), PickerReason.None);
        }

        var all = store.GetAll();
        var state = store.LoadState();
        if (all.Count == 0)
        {
            return new StartPlan(null, PickerReason.FirstStart);
        }

        return choose ? new StartPlan(null, PickerReason.Asked) : new StartPlan(Last(all, state), PickerReason.None);
    }

    /// <summary>The profile opened last (or, when that one's gone, the one opened most recently).</summary>
    public static Profile Last(IReadOnlyList<Profile> all, ProfileState state) =>
        all.FirstOrDefault(p => p.Id == state.Last) ?? all.MaxBy(p => p.LastOpenedUtc ?? p.CreatedUtc)!;

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
