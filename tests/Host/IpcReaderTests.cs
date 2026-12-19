using DotKernel.Ipc;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// What an <see cref="IpcReader"/> tells a server about a request's capabilities (#123): how many a dispatcher has read,
/// and every one of them by position, read or not, so the server can close those the implementation never received.
/// </summary>
public sealed class IpcReaderTests
{
    [Fact]
    public void CountsTheCapabilitiesReadAndGivesEachByPosition()
    {
        var writer = new IpcWriter();
        writer.WriteCapability(11);
        writer.WriteCapability(22);
        writer.WriteCapability(33);
        var reader = default(IpcReader);
        reader.From(ref writer, 0);

        Assert.Equal(0, reader.CapabilitiesRead);
        Assert.Equal(11UL, reader.ReadCapability());
        Assert.Equal(1, reader.CapabilitiesRead);
        Assert.Equal(3, reader.CapabilityCount);
        Assert.Equal(22UL, reader.CapabilityAt(1));
        Assert.Equal(33UL, reader.CapabilityAt(2));
        Assert.Equal(0UL, reader.CapabilityAt(3));
        Assert.Equal(0UL, reader.CapabilityAt(-1));
    }

    [Fact]
    public void ReadingPastTheCapabilitiesFailsWithoutCountingMore()
    {
        var writer = new IpcWriter();
        writer.WriteCapability(7);
        var reader = default(IpcReader);
        reader.From(ref writer, 0);

        reader.ReadCapability();
        Assert.Equal(0UL, reader.ReadCapability());
        Assert.True(reader.Failed);
        Assert.Equal(1, reader.CapabilitiesRead);
    }
}
