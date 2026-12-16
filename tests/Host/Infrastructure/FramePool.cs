using DotKernel.Hal.Contracts;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Physical memory for page-table tests: a buffer of frames, where frame n is at physical address
/// n x 4096 and the "direct map" offset is the buffer's address. Frame 0 is never handed out, so 0 can
/// mean "none". Page-table code reaches it through managed function pointers to static methods, so
/// one pool is current at a time; tests that use it must not run in parallel with each other.
/// </summary>
public sealed unsafe class FramePool : IDisposable
{
    private const int FrameSize = 4096;
    private static FramePool? s_current;
    private readonly NativeBuffer _memory;
    private readonly Stack<ulong> _free = new();

    public FramePool(int frames)
    {
        _memory = new NativeBuffer(frames * FrameSize);
        for (var frame = (ulong)frames - 1; frame >= 1; frame--)
            _free.Push(frame);
        s_current = this;
    }

    /// <summary>Allocations left before the pool reports none, whatever is free; null for no limit.</summary>
    public int? AllocationsLeft { get; set; }

    public int InUse { get; private set; }

    internal PageTableMemory Memory => new(_memory.Address, &Allocate, &Free);

    public ulong* Table(ulong physical) => (ulong*)(_memory.Address + physical);

    public void Dispose()
    {
        if (s_current == this)
            s_current = null;
        _memory.Dispose();
    }

    private static ulong Allocate()
    {
        var pool = s_current ?? throw new InvalidOperationException("no current frame pool");
        if (pool.AllocationsLeft is 0 || pool._free.Count == 0)
            return 0;
        if (pool.AllocationsLeft is { } left)
            pool.AllocationsLeft = left - 1;
        var frame = pool._free.Pop();
        new Span<byte>(pool._memory.Pointer + frame * FrameSize, FrameSize).Clear();
        pool.InUse++;
        return frame * FrameSize;
    }

    private static void Free(ulong physical)
    {
        var pool = s_current ?? throw new InvalidOperationException("no current frame pool");
        if (physical == 0 || physical % FrameSize != 0 || pool._free.Contains(physical / FrameSize))
            throw new InvalidOperationException($"bad free of 0x{physical:x}");
        pool._free.Push(physical / FrameSize);
        pool.InUse--;
    }
}
