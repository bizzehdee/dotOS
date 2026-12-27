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

    // QEMU's own registers behind the firmware's hot-plug methods on q35: which bus, and which slots of it to empty.
    private const int FirmwareEject = 0xCC8;
    private const int FirmwareBus = 0xCD0;

    /// <summary>
    /// Takes the card out of a port whose slot is the firmware's, on x64: with the registers that its methods use, so that neither they nor
    /// the system hear of it.
    /// </summary>
    /// <param name="qmp">The guest.</param>
    /// <param name="port">The root port's name.</param>
    /// <param name="cancellation">Ends it.</param>
    public static async Task PullOutUnannouncedAsync(Qmp qmp, string port, CancellationToken cancellation)
    {
        var bus = await qmp.NumberAsync($"/machine/peripheral/{port}/{port}", "acpi-pcihp-bsel", cancellation);
        await qmp.WritePort32Async(FirmwareBus, (uint)bus, cancellation);
        await qmp.WritePort32Async(FirmwareEject, 1, cancellation);           // the card is in device 0
    }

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
