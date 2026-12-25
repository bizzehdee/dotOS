using System.Buffers.Binary;
using Xunit;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>A PCIe root port of QEMU's whose card is pulled out (#72).</summary>
public static class PcieSlot
{
    // Of a PCI Express capability: the slot's registers (research/index.md).
    private const byte ExpressCapability = 0x10;
    private const int SlotControl = 0x18;
    private const int PowerAndIndicatorsOff = 0x3 << 6 | 0x3 << 8 | 1 << 10;

    /// <summary>
    /// QEMU lets go of a card at once when its slot loses its power; the system did not do that, so it is taken by surprise.
    /// </summary>
    /// <param name="qmp">The guest.</param>
    /// <param name="memorySocket">Where its <see cref="PhysicalMemory"/> is.</param>
    /// <param name="port">The root port's device number on bus 0.</param>
    /// <param name="cancellation">Ends the wait.</param>
    public static async Task PullOutAsync(Qmp qmp, string memorySocket, int port, CancellationToken cancellation)
    {
        var registers = await qmp.ConfigurationSpaceAsync(cancellation) + ((ulong)port << 15);
        await using var memory = await PhysicalMemory.ConnectAsync(memorySocket, cancellation);
        var at = (await memory.ReadAsync(registers + 0x34, 1, cancellation))[0];
        while ((await memory.ReadAsync(registers + at, 1, cancellation))[0] != ExpressCapability)
        {
            at = (await memory.ReadAsync(registers + at + 1, 1, cancellation))[0];
            Assert.NotEqual(0, at);
        }

        var control = BinaryPrimitives.ReadUInt16LittleEndian(await memory.ReadAsync(registers + at + SlotControl, 2, cancellation));
        var off = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(off, (ushort)(control | PowerAndIndicatorsOff));
        await memory.WriteAsync(registers + at + SlotControl, off, cancellation);
    }
}
