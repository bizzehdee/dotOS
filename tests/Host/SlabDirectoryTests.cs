using DotKernel.Core.Mm;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class SlabDirectoryTests
{
    [Fact]
    public void FindsWhatItInsertedAndNothingElse()
    {
        using var table = Table(16);
        var directory = new SlabDirectory((SlabDirectory.Entry*)table.Pointer, 16);

        var entry = directory.Insert(0x1000, 32);
        Assert.True(entry != null);
        Assert.True(directory.Find(0x1000) == entry);
        Assert.True(directory.Find(0x2000) == null);
        Assert.True(directory.Find(0) == null);
        Assert.True(directory.Insert(0x1000, 32) == null);   // present already
        Assert.True(directory.Insert(0, 32) == null);
    }

    [Fact]
    public void SizeClassKeysAreOddAndCannotBeMethodTables()
    {
        Assert.Equal(1UL, SlabDirectory.SizeClassKey(16) & 1);
        Assert.NotEqual(SlabDirectory.SizeClassKey(16), SlabDirectory.SizeClassKey(32));
    }

    [Fact]
    public void RefusesToFillPastHalfAndKeepsEveryEntryWhenMoved()
    {
        using var small = Table(8);
        var directory = new SlabDirectory((SlabDirectory.Entry*)small.Pointer, 8);
        var keys = new List<ulong>();
        for (ulong key = 0x1000; !directory.NeedsGrowth; key += 0x40)
        {
            var entry = directory.Insert(key, (uint)key);
            Assert.True(entry != null);
            entry->Objects = key;
            keys.Add(key);
        }

        Assert.Equal(4, keys.Count);   // half of 8
        Assert.True(directory.Insert(0x9000, 16) == null);

        using var large = Table(32);
        directory.MoveTo((SlabDirectory.Entry*)large.Pointer, 32);
        Assert.Equal(32UL, directory.Capacity);
        foreach (var key in keys)
        {
            var entry = directory.Find(key);
            Assert.True(entry != null);
            Assert.Equal(key, entry->Objects);
            Assert.Equal((uint)key, entry->SlotSize);
        }

        Assert.True(directory.Insert(0x9000, 16) != null);
    }

    [Fact]
    public void KeysThatCollideStillFindEachOther()
    {
        using var table = Table(64);
        var directory = new SlabDirectory((SlabDirectory.Entry*)table.Pointer, 64);
        for (ulong i = 0; i < 31; i++)
            Assert.True(directory.Insert(0x1000 + i * 64 * 8, 16) != null);   // same low hash bits
        for (ulong i = 0; i < 31; i++)
            Assert.True(directory.Find(0x1000 + i * 64 * 8) != null);
    }

    [Fact]
    public void AnEntryIsSixtyFourBytes() => Assert.Equal(SlabDirectory.EntryBytes, sizeof(SlabDirectory.Entry));

    private static NativeBuffer Table(int entries) => new(entries * SlabDirectory.EntryBytes);
}
