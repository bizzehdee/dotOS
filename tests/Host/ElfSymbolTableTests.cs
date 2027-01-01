using System.Text;
using DotKernel.Core.Debug;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

public sealed unsafe class ElfSymbolTableTests
{
    [Fact]
    public void FindsTheFunctionThatContainsAnAddress()
    {
        var builder = new ElfImageBuilder()
            .Function("first", 0x1000, 0x20)
            .Function("second", 0x1040, 0x10);

        using var image = Load(builder);
        Assert.True(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out var table));

        Assert.Equal("first", Find(table, 0x1000));
        Assert.Equal("first", Find(table, 0x101F));
        Assert.Null(Find(table, 0x1020));
        Assert.Equal("second", Find(table, 0x1048));
        Assert.Null(Find(table, 0x1050));
        Assert.Null(Find(table, 0xFFF));
    }

    [Fact]
    public void ReturnsTheFirstMatchInTableOrder()
    {
        var builder = new ElfImageBuilder()
            .Function("Namespace_Type__Method", 0x2000, 0x40)
            .Function("alias", 0x2000, 0x40);

        using var image = Load(builder);
        Assert.True(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out var table));

        Assert.Equal("Namespace_Type__Method", Find(table, 0x2010));
        Assert.True(table.TryFind(0x2010, out var symbol));
        Assert.Equal(0x2000UL, symbol.Value);
        Assert.Equal(0x40UL, symbol.Size);
    }

    [Fact]
    public void SkipsSymbolsThatAreNotSizedFunctions()
    {
        var builder = new ElfImageBuilder()
            .Symbol("data", ElfImageBuilder.TypeObject, 0x3000, 0x100)
            .Function("empty", 0x3000, 0)
            .Function("code", 0x3000, 0x100);

        using var image = Load(builder);
        Assert.True(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out var table));

        Assert.Equal("code", Find(table, 0x3000));
    }

    [Fact]
    public void ADataSymbolWithoutASizeIsForItsOwnAddressAlone()
    {
        // What ILC makes of the MethodTable of a type with references in it (#120).
        var builder = new ElfImageBuilder()
            .Symbol("_ZTV5Shape", ElfImageBuilder.TypeObject, 0x3000, 0)
            .Symbol("label", ElfImageBuilder.TypeFunction, 0x4000, 0);

        using var image = Load(builder);
        Assert.True(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out var table));

        Assert.True(table.TryFindData(0x3000, out var symbol));
        Assert.Equal("_ZTV5Shape", Encoding.ASCII.GetString(symbol.Name, symbol.NameLength));
        Assert.False(table.TryFindData(0x3001, out _));
        Assert.False(table.TryFind(0x4000, out _));
    }

    [Fact]
    public void FindsADataSymbolOnlyThroughTheDataLookup()
    {
        var builder = new ElfImageBuilder()
            .Function("code", 0x3000, 0x100)
            .Symbol("_ZTV5Shape", ElfImageBuilder.TypeObject, 0x3000, 0x30);

        using var image = Load(builder);
        Assert.True(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out var table));

        Assert.True(table.TryFindData(0x3010, out var symbol));
        Assert.Equal("_ZTV5Shape", Encoding.ASCII.GetString(symbol.Name, symbol.NameLength));
        Assert.Equal(0x3000UL, symbol.Value);
        Assert.False(table.TryFindData(0x3030, out _));
        Assert.Equal("code", Find(table, 0x3010));
    }

    [Fact]
    public void ANameOutsideTheStringTableIsSkipped()
    {
        var builder = new ElfImageBuilder()
            .Symbol("broken", ElfImageBuilder.TypeFunction, 0x4000, 0x10, nameOffset: 0x10000)
            .Function("fine", 0x4000, 0x10);

        using var image = Load(builder);
        Assert.True(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out var table));

        Assert.Equal("fine", Find(table, 0x4000));
    }

    [Fact]
    public void ANameWithoutItsNulIsSkipped()
    {
        var builder = new ElfImageBuilder { TruncateLastName = true }.Function("unterminated", 0x5000, 0x10);

        using var image = Load(builder);
        Assert.True(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out var table));

        Assert.Null(Find(table, 0x5000));
    }

    public static TheoryData<string, Action<ElfImageBuilder>> MalformedImages => new()
    {
        { "32-bit class", b => b.Class = 1 },
        { "big-endian", b => b.DataEncoding = 2 },
        { "section header size", b => b.SectionHeaderSize = 40 },
        { "symbol entry size", b => b.SymbolEntrySize = 16 },
        { "symbol table link out of range", b => b.SymbolTableLink = 9 },
        { "linked section not a string table", b => b.StringTableType = 1 },
        { "section table past the end", b => b.SectionTableShift = 0x10000 },
        // offset + length wraps to a small number: a naive bounds check would accept it and read wild memory.
        { "section table offset overflowing", b => b.SectionTableOffset = ulong.MaxValue - 10 },
    };

    [Theory]
    [MemberData(nameof(MalformedImages))]
    public void RejectsMalformedImages(string defect, Action<ElfImageBuilder> corrupt)
    {
        var builder = new ElfImageBuilder().Function("f", 0x1000, 0x10);
        corrupt(builder);

        using var image = Load(builder);

        Assert.False(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out _), defect);
    }

    [Fact]
    public void RejectsABadMagicAndATruncatedHeader()
    {
        var bytes = new ElfImageBuilder().Function("f", 0x1000, 0x10).Build();
        using var image = new NativeBuffer(bytes.Length);
        image.Write(bytes);

        Assert.False(ElfSymbolTable.TryOpen(image.Pointer, 63, out _));
        Assert.False(ElfSymbolTable.TryOpen(null, (ulong)bytes.Length, out _));
        image.Pointer[1] = (byte)'X';
        Assert.False(ElfSymbolTable.TryOpen(image.Pointer, (ulong)image.Size, out _));
    }

    [Fact]
    public void RejectsAnImageCutShortOfItsTables()
    {
        var bytes = new ElfImageBuilder().Function("f", 0x1000, 0x10).Build();
        using var image = new NativeBuffer(bytes.Length);
        image.Write(bytes);

        Assert.False(ElfSymbolTable.TryOpen(image.Pointer, (ulong)bytes.Length - 1, out _));
    }

    private static NativeBuffer Load(ElfImageBuilder builder)
    {
        var bytes = builder.Build();
        var image = new NativeBuffer(bytes.Length);
        image.Write(bytes);
        return image;
    }

    private static string? Find(ElfSymbolTable table, ulong address) =>
        table.TryFind(address, out var symbol)
            ? Encoding.ASCII.GetString(symbol.Name, symbol.NameLength)
            : null;
}
