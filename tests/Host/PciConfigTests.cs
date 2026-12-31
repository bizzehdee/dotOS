using DotOS.Abi;
using DotOS.Drivers;
using Xunit;

namespace DotOS.Tests.Host;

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

    /// <summary>#109: a sleep takes all of it, the MSI-X table in the device's memory too. Bus mastering comes last.</summary>
    [Fact]
    public void WhatASleepTookIsGivenBack()
    {
        var space = Function();
        space.Write16(0x06, 1 << 4);
        space.Write8(0x34, 0x40);
        space.Write16(0x40, 0x5011);                // MSI-X, then MSI, then PCI Express
        space.Write16(0x42, 3);
        space.Write32(0x44, 0x1000 | 1);
        space.Write16(0x50, 0x6005);
        space.Write16(0x52, 1 << 7);
        space.Write16(0x60, 0x0010);
        space.Write16(0x62, 2);
        space.Write32(0x10, 0xFEB0_0008);
        space.Write32(0x18, 0x0000_000C);
        space.Write32(0x1C, 0x0000_0080);
        space.Write8(0x3C, 11);
        space.Write16(0x68, 0x2810);
        space.Write16(0x70, 0x0040);
        space.Write16(0x88, 0x0009);
        var config = new PciConfig(space);
        var table = new MemoryBlock(0x2000);
        Assert.Equal(Status.Ok, config.EnableMsi(0x1_FEE0_1000, 0x31));
        Assert.Equal(Status.Ok, config.EnableMsiX(table, 2, 0xFEE0_2000, 0x42));
        Assert.Equal(Status.Ok, config.EnableMsiX(table, 0, 0xFEE0_3000, 0x43));
        Assert.Equal(Status.Ok, config.EnableMsiX(table, 2, 0xFEE0_4000, 0x44));
        config.Enable(PciCommand.MemorySpace | PciCommand.BusMaster);
        (int At, int Bytes)[] kept = [(0x04, 2), (0x10, 24), (0x3C, 1), (0x42, 2), (0x52, 2), (0x54, 10), (0x68, 2), (0x70, 2), (0x88, 2)];
        var before = kept.Select(each => Bytes(space, each)).ToArray();
        var entries = Bytes(table, (0x1000, 64));

        config.Save();
        foreach (var each in kept)
            Clear(space, each);
        Clear(table, (0x1000, 64));
        space.Write16(0x52, 1 << 7);
        table.Write32(0x100C, 1);
        table.Write32(0x102C, 1);
        Assert.True(config.Restore());
        Assert.Equal(before, kept.Select(each => Bytes(space, each)));
        Assert.Equal(entries, Bytes(table, (0x1000, 64)));

        // Nothing was saved a second time, so nothing is written; and one that is gone says so.
        space.Write32(0x10, 0);
        Assert.True(config.Restore());
        Assert.Equal(0u, space.Read32(0x10));
        config.Save();
        space.Write16(0, 0xFFFF);
        Assert.False(config.Restore());

        static byte[] Bytes(MemoryBlock block, (int At, int Bytes) range) =>
            [.. Enumerable.Range(range.At, range.Bytes).Select(at => block.Read8((ulong)at))];

        static void Clear(MemoryBlock block, (int At, int Bytes) range)
        {
            for (var i = 0; i < range.Bytes; i++)
                block.Write8((ulong)(range.At + i), 0);
        }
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

    /// <summary>#109: only a function that says that it keeps its configuration is turned off.</summary>
    [Theory]
    [InlineData(0x0008, true)]
    [InlineData(0x0000, false)]
    public void AFunctionIsTurnedOffAndOn(ushort control, bool can)
    {
        var space = WithCapabilities(false);
        space.Write16(0x44, (ushort)(control | 0x8100));    // events are on, and one is there
        var config = new PciConfig(space);
        Assert.Equal(can, config.CanTurnOff);
        config.TurnOff();
        Assert.Equal(can ? 0x010B : control | 0x8100, space.Read16(0x44));
        config.TurnOn();
        Assert.Equal(can ? 0x0108 : control | 0x8100, space.Read16(0x44));
    }

    /// <summary>One that the firmware left off is turned on whatever it keeps.</summary>
    [Fact]
    public void OneThatWasLeftOffIsTurnedOn()
    {
        var space = WithCapabilities(false);
        space.Write16(0x44, 0x0003);
        new PciConfig(space).TurnOn();
        Assert.Equal(0, space.Read16(0x44));
        var config = new PciConfig(Function());
        Assert.False(config.CanTurnOff);
        config.TurnOff();
        config.TurnOn();
    }

    // edu's identity, class 0x00FF00, a type 0 header.
    /// <summary>#109: a bridge's buses and windows; and another card in the place of one that was there gets nothing of it.</summary>
    [Fact]
    public void ABridgeGetsItsWindowsBackAndAnotherFunctionNothing()
    {
        var space = Function();
        space.Write8(0x0E, 1);
        for (var at = 0x10; at < 0x34; at += 4)
            space.Write32((ulong)at, (uint)(0x0101_0101 * at));
        space.Write16(0x3E, 0x0003);
        var before = Enumerable.Range(0x10, 0x24).Where(at => at is not (0x1E or 0x1F)).ToDictionary(at => at, at => space.Read8((ulong)at));
        var config = new PciConfig(space);
        config.Enable(PciCommand.MemorySpace | PciCommand.BusMaster);

        config.Save();
        Forget();
        Assert.True(config.Restore());
        Assert.All(before, each => Assert.Equal(each.Value, space.Read8((ulong)each.Key)));
        // The bridge's status, where a one clears.
        Assert.Equal(0, space.Read16(0x1E));
        Assert.Equal((0x0003, 0x0006), (space.Read16(0x3E), space.Read16(0x04) & 0x0006));

        config.Save();
        Forget();
        space.Write16(0x02, 0x11E9);
        Assert.False(config.Restore());
        Assert.Equal((0u, 0), (space.Read32(0x18), space.Read16(0x04)));

        void Forget()
        {
            for (ulong at = 0x10; at < 0x40; at += 4)
                space.Write32(at, 0);
            space.Write16(0x04, 0);
        }
    }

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
