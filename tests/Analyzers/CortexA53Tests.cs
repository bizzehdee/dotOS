using System.Buffers.Binary;
using System.Text;
using DotOS.CortexA53;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>tools/CortexA53 (#244): which sequences are the CPU's faults, and that an image without them does the same.</summary>
public sealed class CortexA53Tests
{
    private const ulong CodeAddress = 0x1_0000;
    private const uint Nop = 0xD503_201F;

    // As llvm-mc encodes them.
    private const uint LdrX2X1 = 0xF940_0022;               // ldr x2, [x1]
    private const uint LdpX2X3 = 0xA940_0C22;               // ldp x2, x3, [x1]
    private const uint StrX2X1 = 0xF900_0022;               // str x2, [x1]
    private const uint PrfmX1 = 0xF980_0020;                // prfm pldl1keep, [x1]
    private const uint LdrD2X1 = 0xFD40_0022;               // ldr d2, [x1]
    private const uint MaddX0X5X6X7 = 0x9B06_1CA0;          // madd x0, x5, x6, x7
    private const uint MaddX0X2X6X7 = 0x9B06_1C40;          // madd x0, x2, x6, x7
    private const uint MulX0X5X6 = 0x9B06_7CA0;             // mul x0, x5, x6
    private const uint MaddW0W5W6W7 = 0x1B06_1CA0;          // madd w0, w5, w6, w7
    private const uint SmaddlX0W5W6X7 = 0x9B26_1CA0;        // smaddl x0, w5, w6, x7
    private const uint UmulhX0X5X6 = 0x9BC6_7CA0;           // umulh x0, x5, x6
    private const uint AdrpX1 = 0x9000_0001;                // adrp x1, .
    private const uint LdrX3X1 = 0xF940_0423;               // ldr x3, [x1, #8]
    private const uint LdrX3X4 = 0xF940_0483;               // ldr x3, [x4, #8]

    [Theory]
    [InlineData(LdrX2X1, MaddX0X5X6X7, true)]
    [InlineData(LdpX2X3, MaddX0X5X6X7, true)]
    [InlineData(StrX2X1, MaddX0X5X6X7, true)]
    [InlineData(PrfmX1, MaddX0X5X6X7, true)]
    [InlineData(LdrD2X1, MaddX0X2X6X7, true)]
    [InlineData(LdrX2X1, SmaddlX0W5W6X7, true)]
    [InlineData(LdrX2X1, MaddX0X2X6X7, true)]               // also when it waits for what is loaded
    [InlineData(LdrX2X1, MulX0X5X6, false)]
    [InlineData(LdrX2X1, MaddW0W5W6W7, false)]
    [InlineData(LdrX2X1, UmulhX0X5X6, false)]
    [InlineData(Nop, MaddX0X5X6X7, false)]
    public void AMultiplyAccumulateRightAfterAMemoryAccessIsFound(uint first, uint second, bool isFound)
    {
        var places = CortexA53Errata.Find(Image([Nop, first, second, Nop]));

        Assert.Equal(isFound ? [new CortexA53Errata.Place(835769, CodeAddress + 8)] : [], places);
    }

    [Theory]
    [InlineData(0xFF8, new[] { AdrpX1, LdrX2X1, LdrX3X1, Nop }, 8)]
    [InlineData(0xFFC, new[] { AdrpX1, StrX2X1, LdrX3X1, Nop }, 8)]
    [InlineData(0xFFC, new[] { AdrpX1, LdrX2X1, Nop, LdrX3X1 }, 12)]
    [InlineData(0xFF4, new[] { AdrpX1, LdrX2X1, LdrX3X1, Nop }, null)]
    [InlineData(0xFF8, new[] { AdrpX1, Nop, LdrX3X1, Nop }, null)]
    [InlineData(0xFF8, new[] { AdrpX1, LdrX2X1, LdrX3X4, Nop }, null)]
    public void AnAdrpAtTheEndOfAPageIsFound(int at, uint[] sequence, int? found)
    {
        var code = Enumerable.Repeat(Nop, 0x1100 / 4).ToArray();
        sequence.CopyTo(code, at / 4);

        var places = CortexA53Errata.Find(Image(code));

        Assert.Equal(found is { } offset ? [new CortexA53Errata.Place(843419, CodeAddress + (ulong)(at + offset))] : [], places);
    }

    [Fact]
    public void TheInstructionMovesToAVeneerAndTheCodeGoesThereAndBack()
    {
        uint[] code = [LdrX2X1, MaddX0X5X6X7, Nop, StrX2X1, SmaddlX0W5W6X7, Nop];
        var image = Image(code, veneers: 2);
        var before = image.ToArray();

        Assert.Equal(2, CortexA53Errata.Fix(image));

        Assert.Empty(CortexA53Errata.Find(image));
        var room = code.Length;
        Assert.Equal((LdrX2X1, Nop, StrX2X1, Nop), (Word(image, 0), Word(image, 2), Word(image, 3), Word(image, 5)));
        Assert.Equal((room, room + 2), (Target(image, 1), Target(image, 4)));
        Assert.Equal((MaddX0X5X6X7, SmaddlX0W5W6X7), (Word(image, room), Word(image, room + 2)));
        Assert.Equal((2, 5), (Target(image, room + 1), Target(image, room + 3)));
        // Nothing else.
        Assert.Equal(6, Enumerable.Range(0, image.Length / 4).Count(i => BitConverter.ToUInt32(image, i * 4) != BitConverter.ToUInt32(before, i * 4)));
        Assert.Equal(0, CortexA53Errata.Fix(image));
    }

    [Fact]
    public void TwoAccessesInARowByTheAdrpNeedOneVeneer()
    {
        // #248: the branch that replaces the first stands between the ADRP's load and the second then, and no branch is part of the fault.
        var code = Enumerable.Repeat(Nop, 0x1100 / 4).ToArray();
        new[] { AdrpX1, LdrX2X1, LdrX3X1, LdrX3X1 }.CopyTo(code, 0xFF8 / 4);
        var image = Image(code);

        Assert.Equal(1, CortexA53Errata.Fix(image));
        Assert.Empty(CortexA53Errata.Find(image));
    }

    [Fact]
    public void TooManyForTheRoomFail()
    {
        var image = Image([LdrX2X1, MaddX0X5X6X7, StrX2X1, MaddX0X5X6X7], veneers: 1);

        Assert.Throws<InvalidDataException>(() => CortexA53Errata.Fix(image));
    }

    [Fact]
    public void DataInTheCodeIsLeftAlone()
    {
        uint[] code = [Nop, LdrX2X1, MaddX0X5X6X7, LdrX2X1, MaddX0X5X6X7, LdrX2X1, MaddX0X5X6X7];

        var marked = CortexA53Errata.Find(Image(code, symbols: [("$x", 0, false), ("$d.1", 1, false), ("$x.2", 3, false), ("$d", 5, false)]));
        // The .NET compiler's functions have no mark.
        var function = CortexA53Errata.Find(Image(code, symbols: [("$d", 1, false), ("method", 5, true)]));

        Assert.Equal([CodeAddress + 16], marked.Select(place => place.Address));
        Assert.Equal([CodeAddress + 24], function.Select(place => place.Address));
    }

    [Fact]
    public void AMarkOfDebuggingInformationHidesNoCode()
    {
        // #246: such a section begins at address 0, so that its marks can have the address of any code.
        var image = Image([Nop, LdrX2X1, MaddX0X5X6X7, Nop], debugMark: 1);

        Assert.Equal([new CortexA53Errata.Place(835769, CodeAddress + 8)], CortexA53Errata.Find(image));
        Assert.Equal(1, CortexA53Errata.Fix(image));
        Assert.Empty(CortexA53Errata.Find(image));
    }

    [Fact]
    public void WhatIsNoImageIsRefused()
    {
        var image = Image([Nop]);

        Assert.Throws<InvalidDataException>(() => CortexA53Errata.Find(new byte[100]));
        Assert.Throws<InvalidDataException>(() => CortexA53Errata.Find(image.AsSpan(0, image.Length - 3 * 64)));
    }

    // One executable segment, and a table of symbols. The room is right behind the code. A debugMark is a $d of a section that is not loaded, with the address of that word.
    private static byte[] Image(uint[] code, int veneers = 1, (string Name, int Word, bool IsFunction)[]? symbols = null, int? debugMark = null)
    {
        const int CodeOffset = 0x1000;
        const int CodeSection = 3;
        const int DebugSection = 4;
        var words = code.Concat(Enumerable.Repeat(0xD420_0000u, veneers * 2)).ToArray();
        (string Name, int Word, bool IsFunction)[] all =
            [("", 0, false), .. symbols ?? [], .. debugMark is { } word ? [("$d", word, false)] : Array.Empty<(string, int, bool)>(), (CortexA53Errata.RoomStart, code.Length, false), (CortexA53Errata.RoomEnd, words.Length, false)];
        var names = new MemoryStream();
        var table = new byte[all.Length * 24];
        for (var i = 0; i < all.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(i * 24), (int)names.Position);
            table[i * 24 + 4] = (byte)(all[i].IsFunction ? 2 : 0);
            var isDebug = debugMark != null && i == 1 + (symbols?.Length ?? 0);
            BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(i * 24 + 6), (ushort)(i == 0 ? 0 : isDebug ? DebugSection : CodeSection));
            BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(i * 24 + 8), i == 0 ? 0 : CodeAddress + (ulong)all[i].Word * 4);
            names.Write(Encoding.ASCII.GetBytes(all[i].Name + "\0"));
        }

        var tableOffset = CodeOffset + words.Length * 4;
        var namesOffset = tableOffset + table.Length;
        var sections = namesOffset + (int)names.Length;
        var image = new byte[sections + 5 * 64];
        "\u007fELF"u8.CopyTo(image);
        image[4] = 2;
        image[5] = 1;
        Write64(image, 32, 64);
        Write64(image, 40, sections);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(60), 5);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(64), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(68), 5);
        Write64(image, 64 + 8, CodeOffset);
        Write64(image, 64 + 16, (long)CodeAddress);
        Write64(image, 64 + 32, words.Length * 4);
        for (var i = 0; i < words.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(CodeOffset + i * 4), words[i]);
        table.CopyTo(image, tableOffset);
        names.ToArray().CopyTo(image, namesOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(sections + 64 + 4), 2);
        Write64(image, sections + 64 + 24, tableOffset);
        Write64(image, sections + 64 + 32, table.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(sections + 64 + 40), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(sections + 128 + 4), 3);
        Write64(image, sections + 128 + 24, namesOffset);
        Write64(image, sections + 128 + 32, names.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(sections + CodeSection * 64 + 4), 1);
        Write64(image, sections + CodeSection * 64 + 8, 6);                 // loaded, executable
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(sections + DebugSection * 64 + 4), 1);
        return image;
    }

    private static void Write64(byte[] image, int at, long value) => BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(at), value);

    private static uint Word(byte[] image, int index) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(0x1000 + index * 4));

    // Where the branch at this word goes, as a word.
    private static int Target(byte[] image, int index)
    {
        var word = Word(image, index);
        Assert.Equal(0x1400_0000u, word & 0xFC00_0000);
        return index + ((int)(word << 6) >> 6);
    }
}
