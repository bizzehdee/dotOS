using DotKernel.Drivers;
using DotKernel.Drivers.Pci;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>Cards that come and go behind a PCI bridge (#66): what is found in a slot, and the addresses it gets.</summary>
public sealed class PciSlotTests
{
    private const ulong MiB = 1 << 20;

    private readonly FakeEcam _ecam = new(buses: 3);
    private readonly List<string> _log = [];
    private readonly FakeEcam.Function _port;
    private readonly HashSet<uint> _held = [];          // pages that a driver has
    private int _open;

    public PciSlotTests()
    {
        // A root port at 0:3 with bus 1, 2 MiB at 0x81000000 and 1 GiB of prefetchable memory at 0xC000000000.
        _port = _ecam.Add(0, 3, 0, 0x1B36, 0x000C, 0x060400, multifunction: false, bridge: true);
        _ecam.Write8(_port.Offset + 0x19, 1);
        _ecam.Write16(_port.Offset + 0x20, 0x8100);
        _ecam.Write16(_port.Offset + 0x22, 0x8110);
        _ecam.Write16(_port.Offset + 0x24, 0x0001);
        _ecam.Write16(_port.Offset + 0x26, 0x3FF1);
        _ecam.Write32(_port.Offset + 0x28, 0xC0);
        _ecam.Write32(_port.Offset + 0x2C, 0xC0);
        _ecam.Write16(_port.Offset + 0x04, 0);
    }

    private PciSlots Slots() => new(PciEnumerator.Enumerate(_ecam, 0, 2), Open, _ => _open--, _log.Add);

    private RegisterBlock Open(uint requesterId)
    {
        if (_held.Contains(requesterId))
            return null!;
        _open++;
        return _ecam.Page(requesterId);
    }

    private FakeEcam.Function Card(int device = 0, int function = 0, bool multifunction = false, ushort id = 0x11E8) =>
        _ecam.Add(1, device, function, 0x1234, id, 0x00FF00, multifunction);

    private (int Gone, int Added) Check(PciSlots slots, uint device = 0)
    {
        Assert.True(slots.TryCheck(1, device, out var gone, out var added));
        Assert.Equal(0, _open);
        return (gone.Count, added.Count);
    }

    private static string[] Bars(PciFunction function) => [.. function.Bars.OrderBy(bar => bar.Index).Select(bar => $"{bar.Index}@{bar.Address:X}+{bar.Size:X}")];

    /// <summary>A driver has the page of a function that is there (#159): the rest of the slot is still looked at.</summary>
    [Fact]
    public void AFunctionWhoseDriverHasThePageStays()
    {
        Card(function: 0, multifunction: true);
        Card(function: 1, multifunction: true);
        Card(function: 2, multifunction: true);
        var slots = Slots();
        _held.Add(0x100);
        _held.Add(0x102);
        Assert.Equal((0, 0), Check(slots));
        _ecam.Remove(1, 0, 1);
        Assert.Equal((1, 0), Check(slots));
        // What answers beside a function that stayed is no new one.
        Card(function: 5);
        Assert.Equal((0, 0), Check(slots));
        // Its driver gave it up, as the card went.
        _held.Clear();
        _ecam.Remove(1, 0, 0);
        _ecam.Remove(1, 0, 2);
        _ecam.Remove(1, 0, 5);
        Assert.Equal((2, 0), Check(slots));
    }

    [Fact]
    public void AnUnknownFunctionWhosePageCannotBeHadIsNotTaken()
    {
        var slots = Slots();
        Card();
        _held.Add(0x100);
        Assert.False(slots.TryCheck(1, 0, out var gone, out var added));
        Assert.Empty(gone);
        Assert.Empty(added);
    }

    [Fact]
    public void ANewCardGetsAddressesFromItsBridge()
    {
        var slots = Slots();
        Assert.Equal((0, 0), Check(slots));
        var card = Card();
        card.Bar(0, 0, MiB, kind: 0);
        card.Bar(1, 0, 0x100, kind: 0);
        card.Bar(2, 0, 0x4000, kind: 2, isPrefetchable: true);
        Assert.Equal((0, 1), Check(slots));
        var found = slots.Functions[^1];
        Assert.Equal(["0@81000000+100000", "1@81100000+100", "2@C000000000+4000"], Bars(found));
        Assert.Equal(0x8100_0000u, _ecam.Read32(card.Offset + 0x10));
        Assert.Equal((0xCu, 0xC0u), (_ecam.Read32(card.Offset + 0x18) & 0xF, _ecam.Read32(card.Offset + 0x1C)));
        // The port passes memory on and lets the card write it.
        Assert.Equal(0x0006, _ecam.Read16(_port.Offset + 0x04) & 0x6);
        Assert.Equal((0, 0), Check(slots));
    }

    [Fact]
    public void AddressesInUseAreNotGivenAgain()
    {
        var there = Card(device: 1);
        there.Bar(0, 0x8100_0000, 0x100, kind: 0);
        var slots = Slots();
        Card().Bar(0, 0, 0x100, kind: 0);
        Assert.Equal((0, 1), Check(slots));
        // Not the rest of the same page either.
        Assert.Equal(["0@81001000+100"], Bars(slots.Functions[^1]));
    }

    [Fact]
    public void ACardWithoutRoomIsNotUsed()
    {
        var slots = Slots();
        Card().Bar(0, 0, 4 * MiB, kind: 0);
        Assert.Equal((0, 0), Check(slots));
        Assert.Equal(["no room for the registers of 1:0.0"], _log);
        // 32-bit prefetchable memory cannot be above 4 GiB.
        Card(device: 1).Bar(0, 0, 4 * MiB, kind: 0, isPrefetchable: true);
        Assert.Equal((0, 0), Check(slots, 1));
    }

    [Fact]
    public void ACardThatWentIsGoneWithAllItsFunctions()
    {
        Card(multifunction: true).Bar(0, 0x8100_0000, MiB, kind: 0);
        Card(function: 2, multifunction: true);
        var slots = Slots();
        Assert.Equal(3, slots.Functions.Count);
        _ecam.Remove(1, 0, 2);
        Assert.Equal((1, 0), Check(slots));
        _ecam.Remove(1, 0, 0);
        Assert.Equal((1, 0), Check(slots));
        Assert.Single(slots.Functions);
    }

    [Fact]
    public void AnotherCardIsTakenOnceTheOldOneIsGone()
    {
        Card().Bar(0, 0x8100_0000, MiB, kind: 0);
        var slots = Slots();
        _ecam.Remove(1, 0, 0);
        Card(id: 0x9999).Bar(0, 0, MiB, kind: 0);
        Assert.Equal((1, 0), Check(slots));
        Assert.Equal((0, 1), Check(slots));
        // The same card plugged in anew has lost its addresses.
        _ecam.Remove(1, 0, 0);
        Card(id: 0x9999).Bar(0, 0, MiB, kind: 0);
        Assert.Equal((1, 0), Check(slots));
        Assert.Equal((0, 1), Check(slots));
        Assert.Equal(["0@81000000+100000"], Bars(slots.Functions[^1]));
    }

    [Fact]
    public void EveryFunctionOfANewCardIsFound()
    {
        var slots = Slots();
        Card(multifunction: true).Bar(0, 0, 0x1000, kind: 0);
        Card(function: 7).Bar(0, 0, 0x1000, kind: 0);
        Assert.Equal((0, 2), Check(slots));
        Assert.Equal(["0@81001000+1000"], Bars(slots.Functions[^1]));
    }

    [Fact]
    public void BridgesAndCardsOnTheHostBridgesOwnBusAreLeftOut()
    {
        var slots = Slots();
        _ecam.Add(1, 0, 0, 0x8086, 0x244E, 0x060400, multifunction: false, bridge: true);
        Assert.Equal((0, 0), Check(slots));
        _ecam.Add(0, 9, 0, 0x1234, 0x11E8, 0x00FF00, multifunction: false).Bar(0, 0, MiB, kind: 0);
        Assert.True(slots.TryCheck(0, 9, out _, out var added));
        Assert.Empty(added);
        Assert.Equal(2, _log.Count);
    }

    [Fact]
    public void TakingASlotTakesWhatIsBehindABridgeInIt()
    {
        var bridge = _ecam.Add(1, 0, 0, 0x8086, 0x244E, 0x060400, multifunction: false, bridge: true);
        _ecam.Write8(bridge.Offset + 0x19, 2);
        _ecam.Add(2, 4, 0, 0x1234, 0x11E8, 0x00FF00, multifunction: false);
        _ecam.Add(2, 5, 0, 0x1234, 0x11E8, 0x00FF00, multifunction: false);
        var slots = Slots();
        Assert.Equal(3, slots.Take(1, 0).Count);
        Assert.Single(slots.Functions);
        Assert.Empty(slots.Take(1, 0));
    }
}
