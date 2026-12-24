using System.Buffers.Binary;
using DotKernel.Drivers;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>An ECAM window of configuration pages; a BAR written with all ones reads back its size mask, as hardware's does.</summary>
internal sealed class FakeEcam(int buses) : RegisterBlock
{
    private readonly byte[] _space = new byte[buses << 20];
    private readonly Dictionary<ulong, (ulong Size, int Kind)> _bars = [];
    private readonly HashSet<ulong> _sizing = [];

    public override ulong Length => (ulong)_space.Length;

    public override bool IsGone => false;

    public Function Add(int bus, int device, int function, ushort vendor, ushort id, uint classCode, bool multifunction, bool bridge = false)
    {
        var offset = (ulong)bus << 20 | (ulong)device << 15 | (ulong)function << 12;
        BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset), vendor);
        BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset + 2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(_space.AsSpan((int)offset + 8), classCode << 8);
        BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset + 4), 0x0006);
        _space[offset + 0x0E] = (byte)((bridge ? 1 : 0) | (multifunction ? 0x80 : 0));
        return new Function(this, offset);
    }

    /// <summary>Takes a function out; its page reads as nothing there.</summary>
    public void Remove(int bus, int device, int function)
    {
        var offset = (ulong)bus << 20 | (ulong)device << 15 | (ulong)function << 12;
        _space.AsSpan((int)offset, 4096).Clear();
        for (ulong at = 0x10; at < 0x28; at += 4)
        {
            _bars.Remove(offset + at);
            _sizing.Remove(offset + at);
        }
    }

    /// <summary>One function's page, as Device gives it.</summary>
    public RegisterBlock Page(uint requesterId) => new PageOf(this, (ulong)requesterId << 12);

    public override byte Read8(ulong offset) => _space[offset];

    public override ushort Read16(ulong offset) => BinaryPrimitives.ReadUInt16LittleEndian(_space.AsSpan((int)offset));

    public override uint Read32(ulong offset)
    {
        if (_sizing.Contains(offset))
            return Mask(offset);
        var value = BinaryPrimitives.ReadUInt32LittleEndian(_space.AsSpan((int)offset));
        return value == 0 && (offset & 0xFFF) == 0 && Read16(offset) == 0 ? 0xFFFF_FFFF : value;
    }

    public override ulong Read64(ulong offset) => Read32(offset) | (ulong)Read32(offset + 4) << 32;

    public override void Write8(ulong offset, byte value) => _space[offset] = value;

    public override void Write16(ulong offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(_space.AsSpan((int)offset), value);

    public override void Write32(ulong offset, uint value)
    {
        if (value == 0xFFFF_FFFF && IsBar(offset))
        {
            _sizing.Add(offset);
            return;
        }

        _sizing.Remove(offset);
        // What kind of BAR it is cannot be written.
        if (_bars.TryGetValue(offset, out var bar))
            value = bar.Kind == 1 ? value & ~3u | 1 : value & ~0xFu | BinaryPrimitives.ReadUInt32LittleEndian(_space.AsSpan((int)offset)) & 0xF;
        BinaryPrimitives.WriteUInt32LittleEndian(_space.AsSpan((int)offset), value);
    }

    public override void Write64(ulong offset, ulong value) => throw new NotSupportedException();

    private bool IsBar(ulong offset) => (offset & 0xFFF) >= 0x10 && (offset & 0xFFF) < 0x28;

    // The size mask a BAR, or the upper half of a 64-bit one, reads back while sized; 0 for an unimplemented BAR.
    private uint Mask(ulong offset)
    {
        if (_bars.TryGetValue(offset, out var bar))
        {
            var low = bar.Kind == 1 ? (uint)(~(bar.Size - 1) & 0xFFFC) | 1 : (uint)(~(bar.Size - 1)) & ~0xFu | (uint)(bar.Kind << 1);
            return low;
        }

        return _bars.TryGetValue(offset - 4, out var lower) && lower.Kind == 2 ? (uint)(~(lower.Size - 1) >> 32) : 0;
    }

    public sealed class Function(FakeEcam ecam, ulong offset)
    {
        public ulong Offset => offset;

        // kind: 0 32-bit memory, 1 I/O, 2 64-bit memory.
        public void Bar(int index, ulong address, ulong size, int kind, bool isPrefetchable = false)
        {
            var at = offset + 0x10 + 4 * (ulong)index;
            ecam.Write32(at, kind == 1 ? (uint)address | 1 : (uint)address | (uint)(kind << 1) | (isPrefetchable ? 8u : 0));
            ecam._bars[at] = (size, kind);
            if (kind == 2)
                ecam.Write32(at + 4, (uint)(address >> 32));
        }
    }

    private sealed class PageOf(FakeEcam ecam, ulong start) : RegisterBlock
    {
        public override ulong Length => 4096;

        public override bool IsGone => false;

        public override byte Read8(ulong offset) => ecam.Read8(start + offset);

        public override ushort Read16(ulong offset) => ecam.Read16(start + offset);

        public override uint Read32(ulong offset) => ecam.Read32(start + offset);

        public override ulong Read64(ulong offset) => ecam.Read64(start + offset);

        public override void Write8(ulong offset, byte value) => ecam.Write8(start + offset, value);

        public override void Write16(ulong offset, ushort value) => ecam.Write16(start + offset, value);

        public override void Write32(ulong offset, uint value) => ecam.Write32(start + offset, value);

        public override void Write64(ulong offset, ulong value) => ecam.Write64(start + offset, value);
    }
}
