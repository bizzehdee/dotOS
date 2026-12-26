using DotKernel.Abi;
using DotKernel.Drivers.Fs;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem.Fat;

/// <summary>
/// A volume over bytes, as Storage gives one (#71): writes are taken in order, a barrier keeps those before it ahead of those after it, and
/// only a flush says what is on the medium. It can fail, and says what a loss of power might leave.
/// </summary>
internal sealed class ModelVolume : IBlockDevice, IDisposable
{
    private const int SectorBytes = 512;

    private readonly List<Dictionary<long, List<byte[]>>> _epochs = [new()];    // since the last flush, by sector, each write to it
    private readonly uint _blockBytes;
    private readonly bool _isRecording;
    private readonly List<Endpoint> _sessions = [];
    private readonly HashSet<ulong> _buffers = [];      // what the requests came in
    private byte[] _medium;
    private bool _hasFailed;

    public ModelVolume(byte[] bytes, uint blockBytes = 512, bool isRecording = false)
    {
        Bytes = bytes;
        _medium = isRecording ? [.. bytes] : [];
        _blockBytes = blockBytes;
        _isRecording = isRecording;
    }

    /// <summary>What a reader sees.</summary>
    public byte[] Bytes { get; }

    /// <summary>A session to it.</summary>
    public VolumeBytes Open()
    {
        _sessions.Add(HostIpc.Serve(new BlockDeviceDispatcher(this)));
        var bytes = VolumeBytes.Open(new BlockDeviceProxy(_sessions[^1]), out var status);
        Assert.Equal(Status.Ok, status);
        return bytes!;
    }

    public bool IsReadOnly { get; init; }

    public int Writes { get; private set; }

    public int Flushes { get; private set; }

    /// <summary>The request after this many from now fails, once.</summary>
    public int FailIn { get; set; } = -1;

    /// <summary>What is served stays in memory until it is stopped, and so does each user's buffer.</summary>
    public void Dispose()
    {
        foreach (var session in _sessions)
            HostIpc.Stop(session);
        foreach (var buffer in _buffers)
            new MemoryObject(buffer).Close();
    }

    public bool FailsFlush { get; set; }

    public Status GetGeometry(out ulong blocks, out uint blockBytes, out uint maxBlocks, out bool isReadOnly)
    {
        blocks = (ulong)Bytes.Length / _blockBytes;
        blockBytes = _blockBytes;
        maxBlocks = 128 * 1024 / _blockBytes;
        isReadOnly = IsReadOnly;
        return Status.Ok;
    }

    public Status Read(ulong block, uint count, MemoryObject buffer, out MemoryObject filled) => Move(block, count, buffer, out filled, isWrite: false);

    public Status Write(ulong block, uint count, MemoryObject buffer, out MemoryObject returned) => Move(block, count, buffer, out returned, isWrite: true);

    public Status Flush()
    {
        if (FailsFlush || Fails())
            return Fail();
        _hasFailed = false;
        Flushes++;
        if (_isRecording)
        {
            _medium = [.. Bytes];
            _epochs.Clear();
            _epochs.Add([]);
        }

        return Status.Ok;
    }

    public Status Barrier()
    {
        if (_hasFailed || Fails())
            return Fail();
        if (_epochs[^1].Count != 0)
            _epochs.Add([]);
        return Status.Ok;
    }

    /// <summary>What may be on the medium if the power fails now: some epochs whole, and of the next one any of its writes.</summary>
    public byte[] AfterPowerCut(Random random)
    {
        byte[] left = [.. _medium];
        var whole = random.Next(_epochs.Count + 1);
        for (var i = 0; i < whole; i++)
        {
            foreach (var (sector, writes) in _epochs[i])
                writes[^1].CopyTo(left, sector * SectorBytes);
        }

        if (whole < _epochs.Count)
        {
            var share = random.NextDouble();
            foreach (var (sector, writes) in _epochs[whole])
            {
                if (random.NextDouble() < share)
                    writes[random.Next(writes.Count)].CopyTo(left, sector * SectorBytes);
            }
        }

        return left;
    }

    private bool Fails() => FailIn >= 0 && FailIn-- == 0;

    private Status Fail()
    {
        _hasFailed = true;
        return Status.DeviceError;
    }

    private Status Move(ulong block, uint count, MemoryObject buffer, out MemoryObject returned, bool isWrite)
    {
        var pages = PageBuffer.Open(buffer, out var status);
        Assert.Equal(Status.Ok, status);
        returned = buffer;
        _buffers.Add(buffer.Handle);
        var at = (long)(block * _blockBytes);
        var bytes = (int)(count * _blockBytes);
        Assert.True(count > 0 && at + bytes <= Bytes.Length && bytes <= pages.Length, $"block {block}, {count} of them");
        if (isWrite && _hasFailed || Fails())
        {
            pages.Detach();
            return isWrite ? Fail() : Status.DeviceError;
        }

        if (isWrite)
        {
            Assert.False(IsReadOnly);
            Writes++;
            pages.Read(0, Bytes.AsSpan((int)at, bytes));
            for (var done = 0; _isRecording && done < bytes; done += SectorBytes)
            {
                var sector = (at + done) / SectorBytes;
                if (!_epochs[^1].TryGetValue(sector, out var writes))
                    _epochs[^1][sector] = writes = [];
                writes.Add(Bytes.AsSpan((int)at + done, SectorBytes).ToArray());
            }
        }
        else
        {
            pages.Write(0, Bytes.AsSpan((int)at, bytes));
        }

        pages.Detach();
        return Status.Ok;
    }
}
