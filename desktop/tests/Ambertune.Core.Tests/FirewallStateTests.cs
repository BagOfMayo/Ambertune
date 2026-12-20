using Ambertune.Core.Pairing;
using static Ambertune.Core.Pairing.FirewallState;

namespace Ambertune.Core.Tests;

public class FirewallStateTests
{
    [Fact]
    public void NoRulesYetIsFine() => Assert.Equal(PhoneReach.Fine, Evaluate([], Private));

    [Fact]
    public void AllowedForPrivateOnAPrivateNetworkIsFine() =>
        Assert.Equal(PhoneReach.Fine, Evaluate([new(true, Private), new(false, Public)], Private));

    [Fact]
    public void CancelledQuestionBlocks() =>
        // Cancel on Windows' question: block rules for private and public.
        Assert.Equal(PhoneReach.Blocked, Evaluate([new(false, Private | Public)], Private));

    [Fact]
    public void BlockWinsOverAllow() =>
        Assert.Equal(PhoneReach.Blocked, Evaluate([new(true, Private), new(false, Private)], Private));

    [Fact]
    public void AllowedForPrivateButOnAPublicNetwork() =>
        Assert.Equal(PhoneReach.PublicNetwork, Evaluate([new(true, Private)], Public));

    [Fact]
    public void AllowedForPrivateOnlyOnAPublicNetworkSaysPublic() =>
        // Allow pressed with only Private ticked: Windows adds an allow for private and a block for public.
        Assert.Equal(PhoneReach.PublicNetwork, Evaluate([new(true, Private), new(false, Public)], Public));

    [Fact]
    public void AllowedOnOneOfTwoNetworksIsFine() =>
        Assert.Equal(PhoneReach.Fine, Evaluate([new(true, Private)], Private | Public));

    [Fact]
    public void BlockedEverywhereOnAPublicNetworkIsBlocked() =>
        Assert.Equal(PhoneReach.Blocked, Evaluate([new(false, Private | Public)], Public));
}
