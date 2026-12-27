using DotKernel.Abi;
using DotKernel.StorageSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Storage;

/// <summary>Which answers count when a disk is to leave (#72).</summary>
public sealed class LeavingDisksTests
{
    private const ulong Long = 20_000_000_000;
    private const ulong Short = 1_000_000;

    private readonly LeavingDisks _leaving = new();

    [Fact]
    public void EachIsListedUntilItEnds()
    {
        _leaving.Begin(20, 200, 2);
        _leaving.Begin(10, 100, 1);
        Assert.True(_leaving.Next(0, out var number, out var first, out var volumes));
        Assert.Equal((10UL, 100UL, 1U), (number, first, volumes));
        Assert.Equal(Status.Ok, _leaving.Answer(10, Status.Ok));
        Assert.True(_leaving.Next(9, out number, out _, out _));
        Assert.Equal(10UL, number);
        Assert.True(_leaving.Next(10, out number, out first, out volumes));
        Assert.Equal((20UL, 200UL, 2U), (number, first, volumes));
        Assert.False(_leaving.Next(20, out _, out _, out _));
        _leaving.End(10);
        _leaving.End(20);
        Assert.False(_leaving.Next(0, out _, out _, out _));
    }

    [Theory]
    [InlineData(Status.Ok)]
    [InlineData(Status.DeviceError)]
    public async Task TheFirstAnswerCounts(Status answer)
    {
        _leaving.Begin(1, 100, 1);
        var waiting = Task.Run(() => _leaving.Wait(1, Long), TestContext.Current.CancellationToken);
        Assert.Equal(Status.Ok, _leaving.Answer(1, answer));
        Assert.Equal(Status.NotFound, _leaving.Answer(1, Status.TimedOut));
        Assert.Equal(answer, await waiting);
    }

    [Fact]
    public void ALateAnswerCountsForNothing()
    {
        _leaving.Begin(1, 100, 1);
        Assert.Equal(Status.TimedOut, _leaving.Wait(1, Short));
        Assert.Equal(Status.NotFound, _leaving.Answer(1, Status.Ok));
        _leaving.End(1);
        // The same disk is asked for again.
        _leaving.Begin(2, 100, 1);
        Assert.Equal(Status.NotFound, _leaving.Answer(1, Status.Ok));
        Assert.Equal(Status.TimedOut, _leaving.Wait(2, Short));
    }

    [Fact]
    public void NobodyIsWaitedForWhenTheDiskGoesByItself()
    {
        _leaving.Begin(1, 100, 1);
        _leaving.Abandon(200);
        _leaving.Abandon(100);
        Assert.Equal(Status.DeviceRemoved, _leaving.Wait(1, Long));
    }
}
