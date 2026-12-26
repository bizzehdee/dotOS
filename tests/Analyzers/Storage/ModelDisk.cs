using System.IO.Compression;
using DotKernel.Abi;
using DotKernel.StorageSubsystem;

namespace DotKernel.Tests.Analyzers.Storage;

/// <summary>
/// A disk (#71) with a volatile cache of its own: what is written reaches <see cref="Medium"/> for certain only with a flush, and
/// before that in any order, or not at all.
/// </summary>
internal sealed class ModelDisk(byte[] medium, int blockBytes = 512, uint maxBlocks = 256) : IDiskLink
{
    private readonly byte[] _buffer = new byte[maxBlocks * (uint)blockBytes];
    private readonly byte[] _current = [.. medium];

    public ModelDisk(int blocks, int blockBytes = 512, uint maxBlocks = 256) : this(new byte[blocks * blockBytes], blockBytes, maxBlocks)
    {
    }

    /// <summary>What a power cut now would certainly leave.</summary>
    public byte[] Medium { get; } = medium;

    /// <summary>For each block, every content it was given since the last flush.</summary>
    public Dictionary<ulong, List<byte[]>> Unsafe { get; } = [];

    /// <summary>What the disk gives when read.</summary>
    public byte[] Current => _current;

    public ulong Blocks => (ulong)(Medium.Length / blockBytes);

    public uint BlockBytes => (uint)blockBytes;

    public uint MaxBlocks => maxBlocks;

    public bool IsReadOnly => false;

    public HashSet<ulong> BadBlocks { get; } = [];

    /// <summary>Asked before each write (false) and flush (true); anything but Ok is what it gives.</summary>
    public Func<bool, Status> Fails { get; set; } = _ => Status.Ok;

    /// <summary>Called after each write and flush.</summary>
    public Action Stepped { get; set; } = () => { };

    public List<(ulong Block, uint Count)> Reads { get; } = [];

    public List<(ulong Block, uint Count)> Writes { get; } = [];

    public int Flushes { get; private set; }

    public static ModelDisk Fixture(string name)
    {
        using var packed = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Storage", "Fixtures", name + ".img.gz")), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        packed.CopyTo(bytes);
        return new ModelDisk(bytes.ToArray());
    }

    public Status Read(ulong block, uint count)
    {
        Check(block, count);
        Reads.Add((block, count));
        for (var i = block; i < block + count; i++)
        {
            if (BadBlocks.Contains(i))
                return Status.DeviceError;
        }

        _current.AsSpan((int)block * blockBytes, (int)count * blockBytes).CopyTo(_buffer);
        return Status.Ok;
    }

    public Status Write(ulong block, uint count)
    {
        Check(block, count);
        Writes.Add((block, count));
        var status = Fails(false);
        // A write that fails may have done a part of its work.
        var done = status == Status.Ok ? count : count / 2;
        for (uint i = 0; i < done; i++)
        {
            var data = _buffer.AsSpan((int)i * blockBytes, blockBytes).ToArray();
            data.CopyTo(_current, (long)(block + i) * blockBytes);
            if (!Unsafe.TryGetValue(block + i, out var given))
                Unsafe[block + i] = given = [];
            given.Add(data);
        }

        Stepped();
        return status;
    }

    public void Close()
    {
    }

    public Status Flush()
    {
        Flushes++;
        var status = Fails(true);
        if (status == Status.Ok)
            _current.CopyTo(Medium, 0);
        else
            Medium.CopyTo(_current, 0);         // the worst it can do: forget what it had taken
        Unsafe.Clear();
        Stepped();
        return status;
    }

    public Status Take(int offset, Span<byte> into)
    {
        _buffer.AsSpan(offset, into.Length).CopyTo(into);
        return Status.Ok;
    }

    public Status Put(int offset, ReadOnlySpan<byte> from)
    {
        from.CopyTo(_buffer.AsSpan(offset));
        return Status.Ok;
    }

    private void Check(ulong block, uint count)
    {
        if (count == 0 || count > maxBlocks || block + count > Blocks)
            throw new InvalidOperationException($"a request for {count} blocks at {block} of {Blocks}");
    }
}
