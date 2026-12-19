using DotKernel.Abi;
using DotKernel.ApiNative;
using DotKernel.Interfaces;
using DotKernel.Name;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>The identities Name mints (#49): for delegators only, fresh each time, never 0 and never a delegator.</summary>
public sealed class NameIdentitiesTests
{
    private const ulong Delegator = 5 | NameBadges.Delegator;

    [Theory]
    [InlineData(0UL)]
    [InlineData(2UL)]
    [InlineData(NameBadges.FirstMinted)]
    public void OnlyDelegatorsMint(ulong caller) => Assert.Equal(Status.MissingRights, new NameIdentities().TryMint(caller, out _));

    [Fact]
    public void MintedBadgesAreFreshAndAboveInitsRange()
    {
        var identities = new NameIdentities();
        var seen = new HashSet<ulong>();
        for (var i = 0; i < 1000; i++)
        {
            Assert.Equal(Status.Ok, identities.TryMint(Delegator, out var badge));
            Assert.True(badge >= NameBadges.FirstMinted);
            Assert.False(NameBadges.IsDelegator(badge));
            Assert.True(seen.Add(badge));
        }
    }
}

/// <summary>ApiNative's table of apps (#49): ids from 2^32, a limit, statuses only once an app has ended, then forgotten.</summary>
public sealed class AppTableTests
{
    [Fact]
    public void AnAppIsKnownByItsBadgeUntilItsStatusIsTaken()
    {
        var table = new AppTable();
        var slot = table.TryAdd("greeter-app", out var badge);
        Assert.True(slot >= 0);
        Assert.True(badge >= AppTable.FirstBadge);
        Assert.Equal(Status.Ok, table.NameOf(badge, out var name));
        Assert.Equal("greeter-app", name);
        Assert.Equal(Status.WouldBlock, table.TakeExitStatus(badge, out _));

        table.MarkEnded(slot, 7);
        Assert.Equal(Status.Ok, table.TakeExitStatus(badge, out var code));
        Assert.Equal(7UL, code);
        Assert.Equal(Status.NotFound, table.TakeExitStatus(badge, out _));
        Assert.Equal(Status.NotFound, table.NameOf(badge, out _));
    }

    [Fact]
    public void OtherCallersAreNotApps()
    {
        var table = new AppTable();
        table.TryAdd("greeter-app", out _);
        Assert.Equal(Status.NotFound, table.NameOf(0, out _));
        Assert.Equal(Status.NotFound, table.NameOf(1, out _));     // Init's badge
    }

    [Fact]
    public void TheTableIsBoundedAndBadgesAreNeverReused()
    {
        var table = new AppTable();
        var badges = new HashSet<ulong>();
        var slots = new int[AppTable.MaxApps];
        for (var i = 0; i < AppTable.MaxApps; i++)
        {
            slots[i] = table.TryAdd("app" + i, out var badge);
            Assert.True(slots[i] >= 0);
            Assert.True(badges.Add(badge));
        }

        Assert.Equal(-1, table.TryAdd("one-more", out _));
        table.Remove(slots[3]);
        Assert.True(table.TryAdd("again", out var reused) >= 0);
        Assert.True(badges.Add(reused));
    }
}
