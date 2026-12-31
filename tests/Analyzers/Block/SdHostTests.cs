using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Block.BcmSdHost;
using Xunit;

namespace DotOS.Tests.Analyzers.Block;

/// <summary>The Raspberry Pi's SD card driver (#133) against a controller and cards that keep to the protocol.</summary>
public sealed class SdHostTests
{
    private readonly SimulatedSdHost _chip = new();
    private readonly List<string> _log = [];
    private readonly List<IDisk> _gone = [];
    private readonly List<IDisk> _found = [];
    private readonly SdController _slot;
    private readonly CompletionWait _wait = new(null);

    public SdHostTests() => _slot = new SdController(new SdHost(_chip, () => _chip.Now += 1000, milliseconds => _chip.Now += (ulong)milliseconds * 1_000_000), _wait,
        milliseconds => _chip.Now += (ulong)milliseconds * 1_000_000, _log.Add);

    [Theory]
    [InlineData(CardKind.Version1, 4096ul)]
    [InlineData(CardKind.Standard, 4096ul)]
    [InlineData(CardKind.High, 262144ul)]
    public void ACardIsFoundWithItsSizeAndHoldsWhatIsWritten(CardKind kind, ulong blocks)
    {
        _chip.Card = new SimulatedCard(kind, blocks);
        var disk = Find();

        Assert.Equal((blocks, 512u, 128u, false), (disk.Blocks, disk.BlockBytes, disk.MaxBlocks, disk.IsReadOnly));
        Assert.Equal([$"card DOTSD, {blocks / 2048} MiB"], _log);
        Assert.True(_chip.IsWide && _chip.Card.IsWide);
        Assert.InRange(_chip.Hertz, 1u, 25_000_000u);
        foreach (var (block, count) in ((ulong, uint)[])[(0, 1), (7, 128), (blocks - 1, 1), (blocks - 128, 128)])
        {
            var pattern = Fill(disk, block, count);
            Assert.Equal(Status.Ok, disk.Write(block, count));
            Assert.Equal(pattern, _chip.Card.Contents(block, count));
            disk.Data.Clear();
            Assert.Equal(Status.Ok, disk.Read(block, count));
            Assert.Equal(pattern, disk.Data[..pattern.Length].ToArray());
        }

        Assert.Equal(Status.Ok, disk.Flush());
        Assert.InRange(_chip.FastestIdentification, 100_000u, 400_000u);
    }

    [Fact]
    public void AnEmptySlotHasNoDiskUntilACardIsPutIn()
    {
        Assert.Equal(Status.Ok, _slot.FindDisks(_found));
        Assert.Empty(_found);

        _chip.Card = new SimulatedCard(CardKind.High, 262144);
        Assert.Equal(Status.Ok, _slot.WaitForChanges(_gone, _found));
        Assert.Empty(_gone);
        Assert.Single(_found);
        Assert.Single(_log);
    }

    [Fact]
    public void ACardThatIsTakenOutIsGoneAndTheNextIsAnother()
    {
        _chip.Card = new SimulatedCard(CardKind.High, 262144);
        var first = Find();
        _chip.Card = null;

        Assert.Equal(Status.DeviceRemoved, first.Read(0, 1));
        Assert.Equal(Status.Ok, _slot.WaitForChanges(_gone, _found));
        Assert.Equal([first], _gone);
        Assert.Empty(_found);

        _gone.Clear();
        _chip.Card = new SimulatedCard(CardKind.High, 524288);
        Assert.Equal(Status.Ok, _slot.WaitForChanges(_gone, _found));
        Assert.Equal(524288ul, Assert.Single(_found).Blocks);
        Assert.Equal(Status.DeviceRemoved, first.Write(0, 1));
    }

    /// <summary>Nothing is written to a card that was swapped between two looks at the slot.</summary>
    [Fact]
    public void AnotherCardInItsPlaceNeverGetsTheWritesOfTheFirst()
    {
        _chip.Card = new SimulatedCard(CardKind.High, 262144) { Serial = 1 };
        var disk = Find();
        var other = _chip.Card = new SimulatedCard(CardKind.High, 262144) { Serial = 2 };
        Fill(disk, 5, 8);

        Assert.Equal(Status.DeviceRemoved, disk.Write(5, 8));
        Assert.All(other.Contents(5, 8), value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData(0x20u, Status.DeviceError)]
    [InlineData(0x08u, Status.DeviceError)]
    [InlineData(0x80u, Status.TimedOut)]
    public void ATransferThatFailsIsTriedAgainAndThenGivenUp(uint error, Status expected)
    {
        _chip.Card = new SimulatedCard(CardKind.High, 262144);
        var disk = Find();
        var pattern = Fill(disk, 40, 16);

        _chip.FailTransfers(1, error);
        Assert.Equal(Status.Ok, disk.Write(40, 16));
        Assert.Equal(pattern, _chip.Card.Contents(40, 16));
        _chip.FailTransfers(2, error);
        Assert.Equal(Status.Ok, disk.Read(40, 16));
        Assert.Equal(pattern, disk.Data[..pattern.Length].ToArray());
        _chip.FailTransfers(3, error);
        Assert.Equal(expected, disk.Read(40, 16));
        // And it is still the same disk.
        Assert.Equal(Status.Ok, disk.Read(40, 16));
    }

    [Fact]
    public void ACardThatIsBusyForLongIsWaitedForAndOneThatStaysBusyIsNot()
    {
        _chip.Card = new SimulatedCard(CardKind.High, 262144) { BusyLooks = 400 };
        var disk = Find();
        Fill(disk, 0, 4);
        Assert.Equal(Status.Ok, disk.Write(0, 4));

        _chip.Card.BusyLooks = int.MaxValue;
        Assert.Equal(Status.TimedOut, disk.Write(0, 4));
    }

    [Fact]
    public void ACardThatRefusesWritesSaysSo()
    {
        _chip.Card = new SimulatedCard(CardKind.High, 262144) { IsProtected = true };

        Assert.True(Find().IsReadOnly);
        Assert.Equal(["card DOTSD, 128 MiB, read-only"], _log);
    }

    [Fact]
    public void AnEjectedCardIsLeftAloneUntilItWasTakenOut()
    {
        _chip.Card = new SimulatedCard(CardKind.High, 262144);
        var disk = Find();
        _slot.PowerOff(disk);
        var looks = 0;
        _chip.Looked = () =>
        {
            looks++;
            if (looks == 3)
                _chip.Card = null;
            else if (looks == 10)
                _chip.Card = new SimulatedCard(CardKind.High, 262144) { Serial = 9 };
        };

        Assert.Equal(Status.Ok, _slot.WaitForChanges(_gone, _found));

        Assert.Empty(_gone);
        Assert.Single(_found);
        Assert.True(looks > 10, "The card was taken before it had been out.");
    }

    [Fact]
    public void CancellingEndsTheWaitAndEveryRequest()
    {
        _chip.Card = new SimulatedCard(CardKind.High, 262144);
        var disk = Find();
        _slot.Cancel();

        Assert.Equal(Status.DeviceRemoved, _slot.WaitForChanges(_gone, _found));
        Assert.Equal(Status.DeviceRemoved, disk.Read(0, 1));
    }

    private IDisk Find()
    {
        Assert.Equal(Status.Ok, _slot.FindDisks(_found));
        var disk = Assert.Single(_found);
        _found.Clear();
        return disk;
    }

    private static byte[] Fill(IDisk disk, ulong block, uint count)
    {
        var bytes = new byte[count * 512];
        new Random((int)block + 1).NextBytes(bytes);
        bytes.CopyTo(disk.Data);
        return bytes;
    }
}
