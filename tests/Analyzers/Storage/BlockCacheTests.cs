using System.Buffers.Binary;
using DotKernel.Abi;
using DotKernel.Ipc;
using DotKernel.StorageSubsystem;
using DotKernel.Tests.Analyzers.Block;
using Xunit;

namespace DotKernel.Tests.Analyzers.Storage;

/// <summary>The Storage subsystem's cache (#71) on a disk that loses, reorders and refuses what it may.</summary>
[Collection(BlockCollection.Name)]
public sealed class BlockCacheTests
{
    private const int Capacity = 16;

    /// <summary>
    /// Any mix of requests behaves as a plain array does, and at every step a power cut would leave a state that respects every
    /// barrier and flush. Each block written carries a number of its own, so what is on the medium tells when it was written.
    /// </summary>
    [Theory]
    [InlineData(512, 256u, 0)]
    [InlineData(512, 3u, 0)]
    [InlineData(4096, 8u, 0)]
    [InlineData(2048, 8u, 0)]
    [InlineData(512, 256u, 15)]
    [InlineData(4096, 8u, 15)]
    public void NoBarrierIsBrokenAndNothingIsLost(int blockBytes, uint maxBlocks, int percentFailing)
    {
        for (var seed = 0; seed < 25; seed++)
            new Run(new Random(seed), blockBytes, maxBlocks, percentFailing).Go(400);
    }

    [Fact]
    public void WhatWasReadOrWrittenIsNotReadAgain()
    {
        var disk = new ModelDisk(1024);
        var cache = new BlockCache(disk, 64);
        Read(cache, 0, 64);
        Read(cache, 5, 30);
        Assert.Equal([(0UL, 64u)], disk.Reads);
        Write(cache, 200, 8, 1);
        Assert.Equal(Filled(8, 1), Read(cache, 200, 8));
        Assert.Single(disk.Reads);
    }

    /// <summary>One block of a unit is written; its neighbours are neither read for it nor written with it.</summary>
    [Fact]
    public void NeighboursAreLeftAlone()
    {
        var disk = new ModelDisk(1024);
        var cache = new BlockCache(disk, 64);
        Write(cache, 9, 1, 7);
        Assert.Empty(disk.Reads);
        Assert.Equal(Status.Ok, cache.Flush(0));
        Assert.Equal([(9UL, 1u)], disk.Writes);
        disk.Current.AsSpan(8 * 512, 512).Fill(3);
        Assert.Equal([.. Filled(1, 3), .. Filled(1, 7), .. Filled(1, 0)], Read(cache, 8, 3));
    }

    [Fact]
    public void ChangesNextToEachOtherAreWrittenAtOnce()
    {
        var disk = new ModelDisk(1024);
        var cache = new BlockCache(disk, 64);
        foreach (var block in new[] { 24UL, 8UL, 16UL })
            Write(cache, block, 8, (byte)block);
        Assert.Equal(Status.Ok, cache.Flush(0));
        Assert.Equal([(8UL, 24u)], disk.Writes);
        Assert.Equal(1, disk.Flushes);
        Assert.Equal(Status.Ok, cache.Flush(0));
        Assert.Equal(1, disk.Flushes);
    }

    [Fact]
    public void ABadBlockHidesOnlyItself()
    {
        var disk = new ModelDisk(1024);
        disk.Current.AsSpan().Fill(5);
        disk.BadBlocks.Add(10);
        var cache = new BlockCache(disk, 64);
        var buffer = PageBuffer.Allocate(8, out _);
        Assert.Equal(Status.DeviceError, cache.Read(8, 8, buffer));
        Assert.Equal(Status.Ok, cache.Read(11, 20, buffer));
        Assert.Equal(Status.Ok, cache.Read(0, 10, buffer));
        buffer.Close();
        Write(cache, 9, 1, 6);
        Assert.Equal(Filled(1, 6), Read(cache, 9, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedWriteBackIsNeitherForgottenNorPassedOver(bool onFlush)
    {
        var disk = new ModelDisk(1024);
        var cache = new BlockCache(disk, 64);
        Write(cache, 3, 1, 1);
        disk.Fails = isFlush => isFlush == onFlush ? Status.DeviceError : Status.Ok;
        Assert.Equal(Status.DeviceError, cache.Flush(100));
        Assert.True(cache.HasFailed);
        Assert.Equal(Status.DeviceError, cache.Flush(200));
        Assert.Equal(Status.DeviceError, cache.Barrier());
        var buffer = PageBuffer.Allocate(1, out _);
        Assert.Equal(Status.DeviceError, cache.Write(4, 1, buffer, 0));
        buffer.Close();
        Assert.Equal(Filled(1, 1), Read(cache, 3, 1));
        Assert.False(cache.IsDue(250, 100));
        Assert.True(cache.IsDue(300, 100));

        disk.Fails = _ => Status.Ok;
        Assert.Equal(Status.Ok, cache.Flush(300));
        Assert.False(cache.HasFailed || cache.HasChanges);
        Assert.Equal(Filled(1, 1), disk.Medium[(3 * 512)..(4 * 512)]);
        Write(cache, 4, 1, 2);
    }

    [Fact]
    public void ItsAgeIsThatOfTheOldestChange()
    {
        var cache = new BlockCache(new ModelDisk(1024), 64);
        Assert.False(cache.IsDue(1000, 1));
        Write(cache, 3, 1, 1, now: 10);
        Write(cache, 9, 1, 1, now: 90);
        Assert.False(cache.IsDue(109, 100));
        Assert.True(cache.IsDue(110, 100));
    }

    [Fact]
    public void ItsSizeIsBounded()
    {
        var cache = new BlockCache(new ModelDisk(8192), Capacity);
        for (ulong block = 0; block + 64 <= 8192; block += 64)
        {
            Write(cache, block, 64, 1);
            Read(cache, 8192 - 64 - block, 64);
            Assert.InRange(cache.Units, 1, Capacity);
            Assert.InRange(cache.ChangedUnits, 0, Capacity / 2);
        }
    }

    private static byte[] Filled(int blocks, byte value) => [.. Enumerable.Repeat(value, blocks * 512)];

    private static byte[] Read(BlockCache cache, ulong block, uint count)
    {
        var buffer = PageBuffer.Allocate((int)count / 8 + 1, out _);
        Assert.Equal(Status.Ok, cache.Read(block, count, buffer));
        var data = new byte[count * 512];
        buffer.Read(0, data);
        buffer.Close();
        return data;
    }

    private static void Write(BlockCache cache, ulong block, uint count, byte value, ulong now = 0)
    {
        var buffer = PageBuffer.Allocate((int)count / 8 + 1, out _);
        buffer.Write(0, Filled((int)count, value));
        Assert.Equal(Status.Ok, cache.Write(block, count, buffer, now));
        buffer.Close();
    }

    /// <summary>A client, what it has done, and the check of what a power cut would leave.</summary>
    private sealed class Run
    {
        private const int DiskBytes = 256 * 1024 + 4096 / 2;       // the last unit is half a one, where blocks allow it
        private const int MostBytes = 32 * 1024;

        private readonly Random _random;
        private readonly int _blockBytes;
        private readonly ModelDisk _disk;
        private readonly BlockCache _cache;
        private readonly List<(long Version, int Epoch)>[] _history;
        private readonly long[] _promised;                          // the version a flush has confirmed
        private long _version;
        private int _epoch;
        private bool _isCalm;

        public Run(Random random, int blockBytes, uint maxBlocks, int percentFailing)
        {
            _random = random;
            _blockBytes = blockBytes;
            _disk = new ModelDisk(DiskBytes / blockBytes, blockBytes, maxBlocks)
            {
                Fails = _ => !_isCalm && random.Next(100) < percentFailing ? Status.DeviceError : Status.Ok,
                Stepped = CutPower,
            };
            _cache = new BlockCache(_disk, Capacity);
            _history = [.. Enumerable.Range(0, (int)_disk.Blocks).Select(_ => new List<(long, int)> { (0, -1) })];
            _promised = new long[_history.Length];
        }

        public void Go(int steps)
        {
            for (var i = 0; i < steps; i++)
            {
                switch (_random.Next(10))
                {
                    case < 4:
                        Write();
                        break;
                    case < 7:
                        Read(_random.Next(_history.Length), _random.Next(1, MostBytes / _blockBytes));
                        break;
                    case < 9:
                        if (_cache.Barrier() == Status.Ok)
                            _epoch++;
                        break;
                    default:
                        Flush();
                        break;
                }
            }

            _isCalm = true;
            Assert.True(Flush());
            for (var block = 0; block < _history.Length; block++)
                Assert.Equal(Latest(block), Version(_disk.Medium, block));
        }

        private bool Flush()
        {
            if (_cache.Flush(0) != Status.Ok)
                return false;
            for (var block = 0; block < _promised.Length; block++)
                _promised[block] = Latest(block);
            return true;
        }

        private void Write()
        {
            var block = _random.Next(_history.Length);
            var count = Math.Min(_random.Next(1, MostBytes / _blockBytes), _history.Length - block);
            var data = new byte[count * _blockBytes];
            var first = _version + 1;
            for (var i = 0; i < count; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(i * _blockBytes), ++_version);
                BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan((i + 1) * _blockBytes - 8), _version);
                // Known before the call: it can write some of them back itself.
                _history[block + i].Add((_version, _epoch));
            }

            var buffer = PageBuffer.Allocate(MostBytes / PageBuffer.PageBytes, out _);
            buffer.Write(0, data);
            var status = _cache.Write((ulong)block, (uint)count, buffer, 0);
            if (status != Status.Ok)
            {
                // Each block is the old one or the new one; the cache says which.
                Assert.Equal(Status.Ok, _cache.Read((ulong)block, (uint)count, buffer));
                buffer.Read(0, data);
                for (var i = 0; i < count; i++)
                {
                    var history = _history[block + i];
                    if (Version(data, i) != first + i)
                        history.RemoveAt(history.Count - 1);
                    Assert.Equal(history[^1].Version, Version(data, i));
                }
            }

            buffer.Close();
        }

        private void Read(int block, int count)
        {
            count = Math.Min(count, _history.Length - block);
            var buffer = PageBuffer.Allocate(MostBytes / PageBuffer.PageBytes, out _);
            Assert.Equal(Status.Ok, _cache.Read((ulong)block, (uint)count, buffer));
            var data = new byte[count * _blockBytes];
            buffer.Read(0, data);
            buffer.Close();
            for (var i = 0; i < count; i++)
                Assert.Equal(Latest(block + i), Version(data, i));
        }

        // Of what the disk had not flushed, any part may have reached the medium.
        private void CutPower()
        {
            var left = new long[_history.Length];
            for (var block = 0; block < left.Length; block++)
            {
                left[block] = Version(_disk.Medium, block);
                if (_disk.Unsafe.TryGetValue((ulong)block, out var given) && _random.Next(2) == 0)
                    left[block] = Version(given[_random.Next(given.Count)], 0);
            }

            var newest = left.Select((version, block) => _history[block].Find(entry => entry.Version == version).Epoch).Max();
            for (var block = 0; block < left.Length; block++)
            {
                Assert.True(left[block] >= _promised[block], $"block {block} lost what a flush had confirmed");
                var due = _history[block].FindLast(entry => entry.Epoch < newest).Version;
                Assert.True(left[block] >= due, $"block {block} has {left[block]}, not {due}, but another one is of the later epoch {newest}");
            }
        }

        private long Latest(int block) => _history[block][^1].Version;

        private long Version(byte[] bytes, int block)
        {
            var version = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(block * _blockBytes));
            Assert.Equal(version, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan((block + 1) * _blockBytes - 8)));
            return version;
        }
    }
}
