using DotKernel.Abi;
using DotKernel.Drivers;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The driver SDK's PCI configuration helper (#53) against an in-memory function: identity, the command register, BAR
/// decoding, the capability walk, and MSI and MSI-X programming.
/// </summary>
public sealed class PciConfigTests
{
    [Fact]
    public void TheIdentityIsReadAndAMissingFunctionIsGone()
    {
        var space = Function();
        var config = new PciConfig(space);
        Assert.Equal((ushort)0x1234, config.VendorId);
        Assert.Equal((ushort)0x11E8, config.DeviceId);
        Assert.Equal(0x00FF00u, config.ClassCode);
        Assert.False(config.IsGone);
        space.Write16(0, 0xFFFF);
        Assert.True(config.IsGone);
        space.Gone = true;
        space.Write16(0, 0x1234);
        Assert.True(config.IsGone);
    }

    /// <summary>What a driver's side says when somebody asks whether its device is still there (#159).</summary>
    [Fact]
    public void AFunctionIsStillThereWhileItHasItsAddresses()
    {
        var space = Function();
        space.Write32(0x10, 0xFEB0_0008);
        space.Write32(0x14, 0x0000_C001);           // I/O, which is not asked for
        space.Write32(0x18, 0x0000_000C);
        space.Write32(0x1C, 0x0000_0080);
        var config = new PciConfig(space);
        ulong[] addresses = [0xFEB0_0000, 0x80_0000_0000];
        Assert.True(config.IsStillAt(addresses));
        Assert.True(config.IsStillAt([]));
        Assert.False(config.IsStillAt([0xC000]));
        // Plugged in anew: the same card, without what it was given.
        space.Write32(0x1C, 0);
        Assert.False(config.IsStillAt(addresses));
        Assert.True(config.IsStillAt([0xFEB0_0000]));
        space.Write32(0x10, 0);
        Assert.False(config.IsStillAt([0xFEB0_0000]));
        // Pulled out.
        space.Write32(0, 0xFFFF_FFFF);
        Assert.False(config.IsStillAt([]));
    }

    [Fact]
    public void CommandBitsAreSetAndClearedAlone()
    {
        var space = Function();
        space.Write16(0x04, 0x0400);
        var config = new PciConfig(space);
        config.Enable(PciCommand.MemorySpace | PciCommand.BusMaster);
        Assert.Equal(PciCommand.MemorySpace | PciCommand.BusMaster | PciCommand.InterruptDisable, config.Command);
        config.Disable(PciCommand.InterruptDisable);
        Assert.Equal(PciCommand.MemorySpace | PciCommand.BusMaster, config.Command);
    }

    [Fact]
    public void BarsDecodeAsMemoryIoAnd64Bit()
    {
        var space = Function();
        space.Write32(0x10, 0xFEB0_0008);           // 32-bit prefetchable memory
        space.Write32(0x14, 0x0000_C001);           // I/O
        space.Write32(0x18, 0x0000_000C);           // 64-bit prefetchable memory, upper half in BAR3
        space.Write32(0x1C, 0x0000_0080);
        space.Write32(0x24, 0x0000_0004);           // 64-bit in the last BAR: no room for its upper half
        var config = new PciConfig(space);

        Assert.True(config.TryGetBar(0, out var memory));
        Assert.Equal((0xFEB0_0000UL, false, false, true), (memory.Address, memory.IsIo, memory.Is64Bit, memory.IsPrefetchable));
        Assert.True(config.TryGetBar(1, out var io));
        Assert.Equal((0xC000UL, true), (io.Address, io.IsIo));
        Assert.True(config.TryGetBar(2, out var wide));
        Assert.Equal((0x80_0000_0000UL, true), (wide.Address, wide.Is64Bit));
        Assert.False(config.TryGetBar(3, out _));    // the upper half
        Assert.False(config.TryGetBar(4, out _));    // unimplemented
        Assert.False(config.TryGetBar(5, out _));
        Assert.False(config.TryGetBar(6, out _));
        Assert.False(config.TryGetBar(-1, out _));

        space.Write8(0x0E, 0x01);                    // a bridge has two, and other registers after them
        Assert.True(config.TryGetBar(0, out _));
        Assert.True(config.TryGetBar(1, out _));
        Assert.False(config.TryGetBar(2, out _));
        space.Write8(0x0E, 0x02);
        Assert.False(config.TryGetBar(0, out _));
    }

    [Fact]
    public void CapabilitiesAreFoundAlongTheListAndALoopEnds()
    {
        var space = WithCapabilities(msi64: true);
        var config = new PciConfig(space);
        Assert.Equal(0x50UL, config.FindCapability(PciConfig.CapabilityMsi));
        Assert.Equal(0x70UL, config.FindCapability(PciConfig.CapabilityMsiX));
        Assert.Equal(0UL, config.FindCapability(0x10));

        space.Write8(0x71, 0x40);                    // the last points back to the first
        Assert.Equal(0UL, config.FindCapability(0x10));

        space.Write16(0x06, 0);                      // no capability list
        Assert.Equal(0UL, config.FindCapability(PciConfig.CapabilityMsi));
    }

    [Fact]
    public void A64BitMsiCapabilityGetsTheAddressAndDataAndOneVector()
    {
        var space = WithCapabilities(msi64: true);
        space.Write16(0x52, 0x0080 | 0x0040);        // 64-bit, and a multiple-message enable left set
        var config = new PciConfig(space);
        Assert.Equal(Status.Ok, config.EnableMsi(0x1_FEE0_1000, 0x41));
        Assert.Equal(0xFEE0_1000u, space.Read32(0x54));
        Assert.Equal(0x1u, space.Read32(0x58));
        Assert.Equal((ushort)0x41, space.Read16(0x5C));
        Assert.Equal((ushort)0x0081, space.Read16(0x52));
    }

    [Fact]
    public void A32BitMsiCapabilityTakesItsDataAt8AndRefusesAHighAddress()
    {
        var space = WithCapabilities(msi64: false);
        var config = new PciConfig(space);
        Assert.Equal(Status.InvalidArgument, config.EnableMsi(0x1_0000_0000, 1));
        Assert.Equal((ushort)0, space.Read16(0x52));
        Assert.Equal(Status.Ok, config.EnableMsi(0xFEE0_0000, 0x22));
        Assert.Equal(0xFEE0_0000u, space.Read32(0x54));
        Assert.Equal((ushort)0x22, space.Read16(0x58));
        Assert.Equal((ushort)1, space.Read16(0x52));
        Assert.Equal(Status.NotFound, new PciConfig(Function()).EnableMsi(0xFEE0_0000, 1));
    }

    [Fact]
    public void AnMsiXEntryIsWrittenUnmaskedAndMsiXTurnedOn()
    {
        var space = WithCapabilities(msi64: true);
        var table = new MemoryBlock(0x1000);
        for (ulong entry = 0; entry < 4; entry++)
            table.Write32(0x800 + entry * 16 + 12, 1);   // every vector masked
        var config = new PciConfig(space);

        Assert.True(config.TryFindMsiXTable(out var bar, out var offset, out var entries));
        Assert.Equal((2, 0x800UL, 4), (bar, offset, entries));
        Assert.Equal(Status.InvalidArgument, config.EnableMsiX(table, 4, 0, 0));
        Assert.Equal(Status.Ok, config.EnableMsiX(table, 1, 0x2_0000_0040, 7));
        Assert.Equal((0x40u, 0x2u, 7u, 0u), (table.Read32(0x810), table.Read32(0x814), table.Read32(0x818), table.Read32(0x81C)));
        Assert.Equal(1u, table.Read32(0x80C));           // other vectors stay masked
        Assert.Equal((ushort)(0x8000 | 3), space.Read16(0x72));
    }

    // edu's identity, class 0x00FF00, a type 0 header.
    private static MemoryBlock Function()
    {
        var space = new MemoryBlock(0x1000);
        space.Write16(0x00, 0x1234);
        space.Write16(0x02, 0x11E8);
        space.Write32(0x08, 0x00FF_0010);
        return space;
    }

    // Capabilities at 0x40 (power management), 0x50 (MSI) and 0x70 (MSI-X: 4 entries in BAR2 at 0x800).
    private static MemoryBlock WithCapabilities(bool msi64)
    {
        var space = Function();
        space.Write16(0x06, 0x0010);
        space.Write8(0x34, 0x40);
        space.Write8(0x40, 0x01);
        space.Write8(0x41, 0x50);
        space.Write8(0x50, PciConfig.CapabilityMsi);
        space.Write8(0x51, 0x70);
        space.Write16(0x52, (ushort)(msi64 ? 0x0080 : 0));
        space.Write8(0x70, PciConfig.CapabilityMsiX);
        space.Write8(0x71, 0x00);
        space.Write16(0x72, 3);
        space.Write32(0x74, 0x800 | 2);
        return space;
    }

    // Registers in memory, little-endian, checked like the real blocks.
    private sealed class MemoryBlock(int bytes) : RegisterBlock
    {
        private readonly byte[] _bytes = new byte[bytes];

        public bool Gone { get; set; }

        public override ulong Length => (ulong)_bytes.Length;

        public override bool IsGone => Gone;

        public override byte Read8(ulong offset) => _bytes[At(offset, 1)];

        public override ushort Read16(ulong offset) => (ushort)Read(offset, 2);

        public override uint Read32(ulong offset) => (uint)Read(offset, 4);

        public override ulong Read64(ulong offset) => Read(offset, 8);

        public override void Write8(ulong offset, byte value) => _bytes[At(offset, 1)] = value;

        public override void Write16(ulong offset, ushort value) => Write(offset, 2, value);

        public override void Write32(ulong offset, uint value) => Write(offset, 4, value);

        public override void Write64(ulong offset, ulong value) => Write(offset, 8, value);

        private ulong Read(ulong offset, int width)
        {
            var at = At(offset, width);
            ulong value = 0;
            for (var i = width - 1; i >= 0; i--)
                value = value << 8 | _bytes[at + i];
            return value;
        }

        private void Write(ulong offset, int width, ulong value)
        {
            var at = At(offset, width);
            for (var i = 0; i < width; i++)
                _bytes[at + i] = (byte)(value >> (8 * i));
        }

        private int At(ulong offset, int width)
        {
            Assert.True(offset + (ulong)width <= Length && offset % (ulong)width == 0, $"a bad access at {offset:x} of width {width}");
            return (int)offset;
        }
    }
}
