using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Name;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The Name subsystem's table (#48): the first registration of a name wins, only its badge may replace or remove it,
/// badge 0 owns nothing, invalid names are refused, and the limits hold. Every handle the table gives back is one the
/// caller must close, and none is lost.
/// </summary>
public sealed class NameRegistryTests
{
    private const ulong A = 2;
    private const ulong B = 3;

    [Fact]
    public void TheFirstRegistrationWinsAndOnlyItsBadgeChangesIt()
    {
        var registry = new NameRegistry();
        Assert.Equal(Status.Ok, registry.Register("dk.test", A, 100, out var replaced));
        Assert.Equal(0UL, replaced);
        Assert.Equal(Status.AlreadyExists, registry.Register("dk.test", B, 200, out replaced));
        Assert.Equal(0UL, replaced);
        Assert.Equal(Status.MissingRights, registry.Unregister("dk.test", B, out var removed));
        Assert.Equal(0UL, removed);

        Assert.Equal(Status.Ok, registry.Lookup("dk.test", out var handle));
        Assert.Equal(100UL, handle);

        Assert.Equal(Status.Ok, registry.Register("dk.test", A, 101, out replaced));
        Assert.Equal(100UL, replaced);
        Assert.Equal(Status.Ok, registry.Lookup("dk.test", out handle));
        Assert.Equal(101UL, handle);

        Assert.Equal(Status.Ok, registry.Unregister("dk.test", A, out removed));
        Assert.Equal(101UL, removed);
        Assert.Equal(Status.NotFound, registry.Lookup("dk.test", out _));
        Assert.Equal(Status.NotFound, registry.Unregister("dk.test", A, out _));

        // Free again: another badge may take it now.
        Assert.Equal(Status.Ok, registry.Register("dk.test", B, 200, out _));
    }

    [Fact]
    public void AnUnbadgedCallerOwnsNothing()
    {
        var registry = new NameRegistry();
        Assert.Equal(Status.MissingRights, registry.Register("dk.test", 0, 100, out _));
        Assert.Equal(Status.Ok, registry.Register("dk.test", A, 100, out _));
        Assert.Equal(Status.MissingRights, registry.Unregister("dk.test", 0, out _));
        Assert.Equal(Status.Ok, registry.Lookup("dk.test", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("test.")]
    [InlineData("a b")]
    public void InvalidNamesAreRefusedEverywhere(string name)
    {
        var registry = new NameRegistry();
        Assert.Equal(Status.InvalidArgument, registry.Register(name, A, 100, out _));
        Assert.Equal(Status.InvalidArgument, registry.Lookup(name, out _));
        Assert.Equal(Status.InvalidArgument, registry.Unregister(name, A, out _));
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void OneBadgeCannotTakeMoreThanItsShare()
    {
        var registry = new NameRegistry();
        for (var i = 0; i < NameRegistry.MaxNamesPerBadge; i++)
            Assert.Equal(Status.Ok, registry.Register("a" + i, A, (ulong)i + 1, out _));
        Assert.Equal(Status.QuotaExceeded, registry.Register("a.more", A, 999, out _));

        // Replacing one of its own still works at the limit, and another badge is unaffected.
        Assert.Equal(Status.Ok, registry.Register("a0", A, 500, out var replaced));
        Assert.Equal(1UL, replaced);
        Assert.Equal(Status.Ok, registry.Register("b0", B, 600, out _));
    }

    [Fact]
    public void TheWholeTableIsBounded()
    {
        var registry = new NameRegistry();
        var badges = NameRegistry.MaxNames / NameRegistry.MaxNamesPerBadge;
        for (var badge = 1; badge <= badges; badge++)
        {
            for (var i = 0; i < NameRegistry.MaxNamesPerBadge; i++)
                Assert.Equal(Status.Ok, registry.Register("n" + badge + "." + i, (ulong)badge, 1, out _));
        }

        Assert.Equal(NameRegistry.MaxNames, registry.Count);
        Assert.Equal(Status.QuotaExceeded, registry.Register("one.more", (ulong)badges + 1, 1, out _));
    }

    [Fact]
    public void RemovingKeepsEveryOtherEntry()
    {
        var registry = new NameRegistry();
        for (var i = 0; i < 10; i++)
            Assert.Equal(Status.Ok, registry.Register("n" + i, A, (ulong)i + 1, out _));
        Assert.Equal(Status.Ok, registry.Unregister("n3", A, out var removed));
        Assert.Equal(4UL, removed);
        for (var i = 0; i < 10; i++)
        {
            if (i == 3)
                continue;
            Assert.Equal(Status.Ok, registry.Lookup("n" + i, out var handle));
            Assert.Equal((ulong)i + 1, handle);
        }
    }
}

/// <summary>What a service name may be (#48).</summary>
public sealed class ServiceNameTests
{
    [Theory]
    [InlineData("a")]
    [InlineData("dk.api.native")]
    [InlineData("sample.greeter-2")]
    [InlineData("A1.b-c.D9")]
    public void AcceptsDottedNamesOfLettersDigitsAndHyphens(string name) => Assert.True(ServiceName.IsValid(name));

    [Theory]
    [InlineData("")]
    [InlineData(".a")]
    [InlineData("a.")]
    [InlineData("a..b")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("a.-b")]
    [InlineData("a_b")]
    [InlineData("a b")]
    [InlineData("tëst")]
    [InlineData("a/b")]
    public void RefusesAnythingElse(string name) => Assert.False(ServiceName.IsValid(name));

    [Fact]
    public void LimitsTheLength()
    {
        Assert.True(ServiceName.IsValid(new string('a', ServiceName.MaxLength)));
        Assert.False(ServiceName.IsValid(new string('a', ServiceName.MaxLength + 1)));
        Assert.False(ServiceName.IsValid(null!));
    }
}
