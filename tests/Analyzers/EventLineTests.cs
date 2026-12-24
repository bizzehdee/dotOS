using DotKernel.Abi;
using DotKernel.Drivers.Acpi;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>An event device's interrupt (#69) in the driver that holds it, against an ACPI subsystem that answers as the test says.</summary>
public sealed class EventLineTests
{
    private const byte Index = 3;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private readonly FakeFirmware _firmware = new();
    private readonly HostIrq _irq = new(isMsi: false);
    private readonly List<byte> _asked = [];
    private ulong _now;

    // Gives each answer in turn; `last` happens with the last one.
    private async Task Run(Action last, params Status[] answers)
    {
        _firmware.Event = index =>
        {
            _asked.Add(index);
            if (_asked.Count == answers.Length)
                last();
            else
                _irq.Raise();
            return answers[_asked.Count - 1];
        };
        _irq.Raise();
        await UntilItEnds();
    }

    private Task UntilItEnds()
    {
        var cancellation = TestContext.Current.CancellationToken;
        return Task.Run(new EventLine("interrupt", Index, _firmware, _irq, () => _now).Run, cancellation).WaitAsync(Limit, cancellation);
    }

    [Fact]
    public async Task EachInterruptIsAskedAboutAndThenAcknowledged()
    {
        _firmware.Event = index =>
        {
            Assert.Equal(_asked.Count, _irq.Acknowledged);
            _asked.Add(index);
            if (_asked.Count == 3)
                _irq.Remove();
            else
                _irq.Raise();
            return Status.Ok;
        };
        _irq.Raise();
        await UntilItEnds();
        Assert.Equal([Index, Index, Index], _asked);
        Assert.Equal(3, _irq.Acknowledged);
    }

    [Fact]
    public async Task AFailedMethodDoesNotEndTheInterrupt()
    {
        await Run(_irq.Remove, Status.WrongType, Status.WrongType, Status.Ok);
        Assert.Equal(3, _irq.Acknowledged);
    }

    [Fact]
    public async Task AnEventWaitsForTheSubsystemToComeBack()
    {
        await Run(_irq.Remove, Status.PeerDied, Status.WouldBlock, Status.WouldBlock, Status.Ok);
        Assert.Equal(1, _irq.Acknowledged);
    }

    [Fact]
    public async Task ARemovedDeviceEndsTheWaitForTheSubsystem()
    {
        await Run(_irq.Remove, Status.WouldBlock);
        Assert.Equal(0, _irq.Acknowledged);
    }

    [Theory]
    [InlineData(Status.NotFound)]
    [InlineData(Status.DeviceRemoved)]
    [InlineData(Status.InvalidHandle)]
    public async Task AnInterruptThatNobodyHandlesIsGivenUp(Status answer)
    {
        await Run(() => { }, answer);
        Assert.Equal(0, _irq.Acknowledged);
        Assert.Equal(Status.InvalidHandle, _irq.Wait());
    }

    [Fact]
    public async Task AnInterruptThatDoesNotStopIsGivenUp()
    {
        _firmware.Event = index =>
        {
            _asked.Add(index);
            _irq.Raise();
            return Status.Ok;
        };
        _irq.Raise();
        await UntilItEnds();
        Assert.Equal(EventLine.MostInASecond + 1, _asked.Count);
        Assert.Equal(Status.InvalidHandle, _irq.Wait());
    }

    [Fact]
    public async Task ManyInterruptsOverTimeAreNoStorm()
    {
        const int many = 3 * EventLine.MostInASecond;
        _firmware.Event = index =>
        {
            _asked.Add(index);
            // Two thirds of the limit in each second.
            _now += 1_500_000;
            if (_asked.Count == many)
                _irq.Remove();
            else
                _irq.Raise();
            return Status.Ok;
        };
        _irq.Raise();
        await UntilItEnds();
        Assert.Equal(many, _irq.Acknowledged);
    }
}
