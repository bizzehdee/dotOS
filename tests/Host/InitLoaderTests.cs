using System.Buffers.Binary;
using System.Formats.Tar;
using System.Text;
using DotKernel.Core.Boot;
using DotKernel.Core.Elf;
using DotKernel.Hal.Contracts;
using DotOS.Tests.Host.Infrastructure;
using Xunit;
using P = DotOS.Tests.Host.Infrastructure.PieImageBuilder;

namespace DotOS.Tests.Host;

/// <summary>
/// The pure parts of loading Init (#30): the initrd's ustar reader, the static-PIE parser on a good image and on every
/// rule it enforces, and the TLS layout per variant.
/// </summary>
public sealed unsafe class InitLoaderTests
{
    private static readonly ElfRules X64 = new(62, 0, 0, 8, false, 16);
    private static readonly ElfRules RiscV = new(243, 0x4, 0x5, 3, true, 0);

    // #48: the user runtime's loader takes its rules from its own e_machine; each must be what its HAL gives the kernel.
    [Theory]
    [InlineData((ushort)62)]
    [InlineData((ushort)183)]
    [InlineData((ushort)243)]
    public void EachMachineHasTheRulesItsPsAbiGives(ushort machine)
    {
        Assert.True(ElfRules.TryForMachine(machine, out var rules));
        Assert.Equal(machine, rules.Machine);
        var expected = machine switch
        {
            62 => X64,
            183 => new ElfRules(183, 0, 0, 1027, true, 16),
            _ => RiscV,
        };
        Assert.Equal(expected.RequiredFlags, rules.RequiredFlags);
        Assert.Equal(expected.AllowedFlags, rules.AllowedFlags);
        Assert.Equal(expected.RelativeRelocation, rules.RelativeRelocation);
        Assert.Equal(expected.TlsAboveThreadPointer, rules.TlsAboveThreadPointer);
        Assert.Equal(expected.TlsControlBlockBytes, rules.TlsControlBlockBytes);
    }

    [Theory]
    [InlineData((ushort)0)]
    [InlineData((ushort)3)]
    [InlineData((ushort)40)]
    public void OtherMachinesHaveNoRules(ushort machine) => Assert.False(ElfRules.TryForMachine(machine, out _));

    // #49: the subsystem note, in a PT_NOTE segment in place of PT_GNU_STACK, in the headers' page after the program headers.
    private const int NoteOffset = 0x400;

    private static byte[] WithNote(byte[] note, ulong segmentBytes = 0)
    {
        var bytes = new P().Build();
        note.CopyTo(bytes, NoteOffset);
        P.WriteProgramHeader(bytes, P.Stack, 4, 4, NoteOffset, NoteOffset, segmentBytes == 0 ? (ulong)note.Length : segmentBytes, segmentBytes == 0 ? (ulong)note.Length : segmentBytes, 4);
        return bytes;
    }

    private static byte[] Note(string owner, uint type, string descriptor)
    {
        static byte[] Padded(string text)
        {
            var raw = Encoding.ASCII.GetBytes(text + "\0");
            var padded = new byte[(raw.Length + 3) & ~3];
            raw.CopyTo(padded, 0);
            return padded;
        }

        var name = Padded(owner);
        var value = Padded(descriptor);
        var note = new byte[12 + name.Length + value.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(note, (uint)owner.Length + 1);
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(4), (uint)descriptor.Length + 1);
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(8), type);
        name.CopyTo(note, 12);
        value.CopyTo(note, 12 + name.Length);
        return note;
    }

    private static bool FindsNative(byte[] bytes)
    {
        using var buffer = new NativeBuffer(bytes.Length);
        buffer.Write(bytes);
        Assert.Equal(ElfLoadError.None, ElfImage.Parse(buffer.Pointer, (ulong)bytes.Length, X64, out var image));
        return image.TryFindNote("dotOS", 1, out var descriptor, out var length) && ElfImage.TextIs(descriptor, length, "native");
    }

    [Fact]
    public void FindsTheSubsystemNoteAfterOthers()
    {
        var other = Note("GNU", 5, "xyz");
        var ours = Note("dotOS", 1, "native");
        Assert.True(FindsNative(WithNote([.. other, .. ours])));
    }

    [Theory]
    [InlineData("dotOS", 2u, "native")]
    [InlineData("dotOSX", 1u, "native")]
    [InlineData("DotKerne", 1u, "native")]
    [InlineData("dotOS", 1u, "posix")]
    [InlineData("dotOS", 1u, "nativ")]
    public void AnotherNoteIsNotTheNativeOne(string owner, uint type, string descriptor) =>
        Assert.False(FindsNative(WithNote(Note(owner, type, descriptor))));

    [Fact]
    public void AnImageWithoutTheNoteHasNone() => Assert.False(FindsNative(new P().Build()));

    [Fact]
    public void ANoteLongerThanItsSegmentIsNotRead()
    {
        var note = Note("dotOS", 1, "native");
        BinaryPrimitives.WriteUInt32LittleEndian(note.AsSpan(4), 0x1000);
        Assert.False(FindsNative(WithNote(note)));
        Assert.False(FindsNative(WithNote(Note("dotOS", 1, "native"), 12)));
    }

    [Fact]
    public void ANoteSegmentOutsideTheFileIsRefused()
    {
        var bytes = new P().Build();
        P.WriteProgramHeader(bytes, P.Stack, 4, 4, 0x2FF0, 0x2FF0, 0x100, 0x100, 4);
        Assert.Equal(ElfLoadError.BadNote, Parse(bytes, X64, out _));
    }

    [Fact]
    public void EveryLoadErrorHasWords()
    {
        foreach (var error in Enum.GetValues<ElfLoadError>())
            Assert.NotEqual("?", ElfLoadErrors.Describe(error));
    }

    [Fact]
    public void ParsesAStaticPie()
    {
        var error = Parse(new P().Build(), X64, out var image);

        Assert.Equal(ElfLoadError.None, error);
        Assert.Equal(3, image.SegmentCount);
        Assert.Equal(P.CodeAddress, image.Entry);
        Assert.True(image.SegmentExecutable(1) && !image.SegmentWritable(1));
        Assert.True(image.SegmentWritable(2) && !image.SegmentExecutable(2));
        Assert.Equal(0UL, image.SpanStart);
        Assert.Equal(0x3000UL, image.SpanEnd);
        Assert.Equal(3UL, image.RelocationCount);
        Assert.True(image.HasTls);
        Assert.Equal(16UL, image.TlsFileBytes);
        Assert.Equal(64UL, image.TlsMemoryBytes);
        Assert.Equal(P.DataAddress, image.RelroStart);
        Assert.Equal(P.DataAddress + 0x400, image.RelroEnd);
    }

    [Fact]
    public void ReadsTheRelocations()
    {
        var bytes = new P().Build();
        fixed (byte* file = bytes)
        {
            Assert.Equal(ElfLoadError.None, ElfImage.Parse(file, (ulong)bytes.Length, X64, out var image));
            for (ulong i = 0; i < image.RelocationCount; i++)
            {
                image.Relocation(i, out var offset, out var addend);
                Assert.Equal(P.TargetAddress + i * 8, offset);
                Assert.Equal(P.CodeAddress + i, addend);
            }
        }
    }

    public static TheoryData<string, int> Breakages => new()
    {
        { "short", (int)ElfLoadError.TooSmall },
        { "class32", (int)ElfLoadError.NotElf64LittleEndian },
        { "big-endian", (int)ElfLoadError.NotElf64LittleEndian },
        { "executable", (int)ElfLoadError.NotPositionIndependent },
        { "machine", (int)ElfLoadError.WrongMachine },
        { "program headers past the end", (int)ElfLoadError.BadProgramHeaders },
        { "program header size", (int)ElfLoadError.BadProgramHeaders },
        { "interpreter", (int)ElfLoadError.NeedsInterpreter },
        { "unknown segment", (int)ElfLoadError.UnsupportedSegment },
        { "executable stack", (int)ElfLoadError.ExecutableStack },
        { "writable code", (int)ElfLoadError.WritableAndExecutable },
        { "segment past the end", (int)ElfLoadError.SegmentOutsideFile },
        { "memory smaller than file", (int)ElfLoadError.SegmentOutsideFile },
        { "page offset mismatch", (int)ElfLoadError.SegmentMisaligned },
        { "small alignment", (int)ElfLoadError.SegmentMisaligned },
        { "out of order", (int)ElfLoadError.SegmentsOverlap },
        { "shared page", (int)ElfLoadError.SegmentsOverlap },
        { "huge", (int)ElfLoadError.TooLarge },
        { "entry in data", (int)ElfLoadError.EntryNotExecutable },
        { "needed library", (int)ElfLoadError.UnsupportedDynamicTag },
        { "text relocations", (int)ElfLoadError.UnsupportedDynamicTag },
        { "plt relocations", (int)ElfLoadError.UnsupportedRelocation },
        { "no DT_NULL", (int)ElfLoadError.BadDynamic },
        { "dynamic outside segments", (int)ElfLoadError.BadDynamic },
        { "rela entry size", (int)ElfLoadError.BadDynamic },
        { "rela outside file", (int)ElfLoadError.BadDynamic },
        { "absolute relocation", (int)ElfLoadError.UnsupportedRelocation },
        { "relocation with a symbol", (int)ElfLoadError.UnsupportedRelocation },
        { "relocation into code", (int)ElfLoadError.RelocationOutsideWritable },
        { "relocation misaligned", (int)ElfLoadError.RelocationOutsideWritable },
        { "relocation past the segment", (int)ElfLoadError.RelocationOutsideWritable },
        { "second TLS", (int)ElfLoadError.BadTls },
        { "TLS alignment", (int)ElfLoadError.BadTls },
        { "TLS memory smaller than file", (int)ElfLoadError.BadTls },
        { "RELRO outside", (int)ElfLoadError.BadRelro },
    };

    [Theory]
    [MemberData(nameof(Breakages))]
    public void RefusesEveryBrokenRule(string breakage, int expected)
    {
        var bytes = new P().Build();
        var length = Break(bytes, breakage);
        Assert.Equal((ElfLoadError)expected, Parse(bytes.AsSpan(0, length).ToArray(), X64, out _));
    }

    [Theory]
    [InlineData(0x5u, (int)ElfLoadError.None)]       // RVC and double-float
    [InlineData(0x4u, (int)ElfLoadError.None)]       // double-float only
    [InlineData(0x1u, (int)ElfLoadError.WrongFlags)] // soft-float
    [InlineData(0xDu, (int)ElfLoadError.WrongFlags)] // RVE
    public void RiscVImagesNeedTheDoubleFloatAbi(uint flags, int expected)
    {
        var bytes = new P { Machine = 243, Flags = flags, RelativeType = 3 }.Build();
        Assert.Equal((ElfLoadError)expected, Parse(bytes, RiscV, out _));
    }

    [Fact]
    public void ThousandsOfRandomCorruptionsNeverPassAnUnsafeImage()
    {
        var good = new P().Build();
        var random = new Random(30);
        for (var round = 0; round < 20_000; round++)
        {
            var bytes = (byte[])good.Clone();
            for (var flips = random.Next(1, 8); flips > 0; flips--)
                bytes[random.Next(0, 0x400)] = (byte)random.Next(256);   // headers, program headers, dynamic, relocations
            if (Parse(bytes, X64, out var image) != ElfLoadError.None)
                continue;

            // Whatever passes must still be safe to load.
            for (var i = 0; i < image.SegmentCount; i++)
            {
                Assert.False(image.SegmentWritable(i) && image.SegmentExecutable(i));
                Assert.True(image.SegmentFileOffset(i) + image.SegmentFileBytes(i) <= (ulong)bytes.Length);
                Assert.True(image.SegmentFileBytes(i) <= image.SegmentMemoryBytes(i));
            }

            Assert.True(image.SpanEnd - image.SpanStart <= ElfImage.MaxSpanBytes);
        }
    }

    [Fact]
    public void FindsAFileInAUstarArchive()
    {
        var archive = Tar(("init", "abcdef"u8.ToArray()), ("other", new byte[1000]));
        Assert.True(Find(archive, "init", out var data));
        Assert.Equal("abcdef", Encoding.ASCII.GetString(data));
        Assert.True(Find(archive, "other", out data));
        Assert.Equal(1000, data.Length);
        Assert.False(Find(archive, "missing", out _));
        Assert.False(Find(archive, "ini", out _));
    }

    [Fact]
    public void FindsANameThatFillsItsWholeField()
    {
        var name = new string('n', 100);
        Assert.True(Find(Tar((name, [1, 2, 3])), name, out var data));
        Assert.Equal(3, data.Length);
    }

    [Theory]
    [InlineData("checksum")]
    [InlineData("magic")]
    [InlineData("size past the end")]
    [InlineData("size not octal")]
    [InlineData("truncated")]
    public void RefusesAMalformedArchive(string breakage)
    {
        var archive = Tar(("first", new byte[10]), ("init", [7]));
        switch (breakage)
        {
            case "checksum":
                archive[148] ^= 1;
                break;
            case "magic":
                archive[257] = (byte)'x';
                break;
            case "size past the end":
                Encoding.ASCII.GetBytes("77777777777\0").CopyTo(archive, 124);
                FixChecksum(archive);
                break;
            case "size not octal":
                archive[124] = (byte)'9';
                FixChecksum(archive);
                break;
            case "truncated":
                Array.Resize(ref archive, 700);
                break;
        }

        Assert.False(Find(archive, "init", out _));
    }

    [Fact]
    public void StopsAtTheEndOfArchiveBlock()
    {
        var archive = Tar(("first", new byte[10]));
        Assert.False(Find(archive, "init", out _));
        Assert.False(Find(new byte[1024], "init", out _));
        Assert.False(Find([], "init", out _));
    }

    [Theory]
    // x64, variant II: the data ends alignUp(memsz, align) below the thread pointer, as lld's offsets expect (#117);
    // the thread pointer at 16 or more, a 16-byte control block from there.
    [InlineData(false, 16UL, 24UL, 8UL, 48UL, 32UL, 8UL)]
    [InlineData(false, 16UL, 64UL, 64UL, 80UL, 64UL, 0UL)]
    [InlineData(false, 16UL, 20UL, 4UL, 48UL, 32UL, 12UL)]
    // arm64, variant I with a 16-byte control block: the thread pointer at the start, data after the block.
    [InlineData(true, 16UL, 24UL, 8UL, 40UL, 0UL, 16UL)]
    [InlineData(true, 16UL, 24UL, 64UL, 88UL, 0UL, 64UL)]
    // riscv64, variant I with no control block: data at the thread pointer.
    [InlineData(true, 0UL, 24UL, 8UL, 24UL, 0UL, 0UL)]
    public void LaysOutTlsByVariant(bool above, ulong controlBlock, ulong memory, ulong align, ulong blockBytes, ulong threadPointer, ulong data)
    {
        var layout = TlsLayout.Compute(above, controlBlock, memory, align);
        Assert.Equal(blockBytes, layout.BlockBytes);
        Assert.Equal(threadPointer, layout.ThreadPointerOffset);
        Assert.Equal(data, layout.DataOffset);
        Assert.True(layout.BlockAlign >= align && layout.BlockAlign >= 16);
        if (!above)
            Assert.Equal(layout.ThreadPointerOffset - ((memory + align - 1) & ~(align - 1)), layout.DataOffset);
    }

    private static ElfLoadError Parse(byte[] bytes, ElfRules rules, out ElfImage image)
    {
        using var buffer = new NativeBuffer(Math.Max(bytes.Length, 1));
        buffer.Write(bytes);
        return ElfImage.Parse(buffer.Pointer, (ulong)bytes.Length, rules, out image);
    }

    // Applies one breakage to a good image; returns the length to keep.
    private static int Break(byte[] bytes, string breakage)
    {
        var span = bytes.AsSpan();
        void Header(int index, uint type, uint flags, ulong offset, ulong address, ulong fileBytes, ulong memoryBytes, ulong align) =>
            P.WriteProgramHeader(bytes, index, type, flags, offset, address, fileBytes, memoryBytes, align);
        void Dynamic(int index, long tag, ulong value) => P.WriteDynamic(bytes, (int)P.DynamicAddress, index, tag, value);

        switch (breakage)
        {
            case "short": return 40;
            case "class32": bytes[4] = 1; break;
            case "big-endian": bytes[5] = 2; break;
            case "executable": BinaryPrimitives.WriteUInt16LittleEndian(span[16..], 2); break;
            case "machine": BinaryPrimitives.WriteUInt16LittleEndian(span[18..], 183); break;
            case "program headers past the end": BinaryPrimitives.WriteUInt64LittleEndian(span[32..], 0x2FF0); break;
            case "program header size": BinaryPrimitives.WriteUInt16LittleEndian(span[54..], 32); break;
            case "interpreter": Header(P.Stack, 3, 4, 0, 0, 8, 8, 1); break;
            case "unknown segment": Header(P.Stack, 0x1234_5678, 4, 0, 0, 0, 0, 1); break;
            case "executable stack": Header(P.Stack, 0x6474_E551, 7, 0, 0, 0, 0, 16); break;
            case "writable code": Header(P.LoadCode, 1, 7, P.CodeAddress, P.CodeAddress, 0x100, 0x100, 0x1000); break;
            case "segment past the end": Header(P.LoadData, 1, 6, P.DataAddress, P.DataAddress, 0x2000, 0x2000, 0x1000); break;
            case "memory smaller than file": Header(P.LoadData, 1, 6, P.DataAddress, P.DataAddress, 0x900, 0x100, 0x1000); break;
            case "page offset mismatch": Header(P.LoadData, 1, 6, P.DataAddress, P.DataAddress + 8, 0x900, 0x1000, 0x1000); break;
            case "small alignment": Header(P.LoadData, 1, 6, P.DataAddress, P.DataAddress, 0x900, 0x1000, 16); break;
            // Page-congruent with their file offsets, so only the order rule is broken.
            case "out of order": Header(P.LoadData, 1, 6, P.DataAddress, 0, 0x900, 0x1000, 0x1000); break;
            case "shared page": Header(P.LoadData, 1, 6, P.DataAddress, P.CodeAddress, 0x100, 0x100, 0x1000); break;
            case "huge": Header(P.LoadData, 1, 6, P.DataAddress, P.DataAddress, 0x900, 1UL << 40, 0x1000); break;
            case "entry in data": BinaryPrimitives.WriteUInt64LittleEndian(span[24..], P.DataAddress); break;
            case "needed library": Dynamic(4, 1, 0); break;
            case "text relocations": Dynamic(4, 30, 0x4); break;
            case "plt relocations": Dynamic(4, 2, 24); break;
            case "no DT_NULL": Dynamic(5, 0x6FFF_FFFB, 0); Header(P.Dynamic, 2, 6, P.DynamicAddress, P.DynamicAddress, 6 * 16, 6 * 16, 8); break;
            case "dynamic outside segments": Header(P.Dynamic, 2, 6, 0x2F00, 0x5000, 6 * 16, 6 * 16, 8); break;
            case "rela entry size": Dynamic(2, 9, 16); break;
            case "rela outside file": Dynamic(0, 7, 0x2FF0); break;
            case "absolute relocation": P.WriteRelocation(span, 1, P.TargetAddress, 1, 0); break;
            case "relocation with a symbol": P.WriteRelocation(span, 1, P.TargetAddress, (1UL << 32) | 8, 0); break;
            case "relocation into code": P.WriteRelocation(span, 1, P.CodeAddress, 8, 0); break;
            case "relocation misaligned": P.WriteRelocation(span, 1, P.TargetAddress + 4, 8, 0); break;
            case "relocation past the segment": P.WriteRelocation(span, 1, P.DataAddress + 0xFFC, 8, 0); break;
            case "second TLS": Header(P.Stack, 7, 4, P.TlsAddress, P.TlsAddress, 16, 64, 16); break;
            case "TLS alignment": Header(P.Tls, 7, 4, P.TlsAddress, P.TlsAddress, 16, 64, 3); break;
            case "TLS memory smaller than file": Header(P.Tls, 7, 4, P.TlsAddress, P.TlsAddress, 64, 16, 16); break;
            case "RELRO outside": Header(P.Relro, 0x6474_E552, 4, 0x5000, 0x5000, 0x100, 0x100, 1); break;
            default: throw new ArgumentException(breakage);
        }

        return bytes.Length;
    }

    [Fact]
    public unsafe void EveryMemberIsWalkedInOrderAndAMalformedOneEndsTheWalk()
    {
        var archive = Tar(("drivers/a/driver.manifest", "a"u8.ToArray()), ("init", new byte[700]), ("drivers/b/driver.manifest", "bb"u8.ToArray()));
        using var buffer = new NativeBuffer(archive.Length);
        buffer.Write(archive);
        var seen = new List<(string, ulong)>();
        ulong offset = 0;
        while (TarArchive.TryNext(buffer.Pointer, (ulong)archive.Length, ref offset, out var name, out var data, out var size))
            seen.Add((name, size));
        Assert.Equal([("drivers/a/driver.manifest", 1UL), ("init", 700UL), ("drivers/b/driver.manifest", 2UL)], seen);

        archive[1024 + 5] ^= 0x01;                           // a byte of the second header (after one data block): its checksum no longer holds
        buffer.Write(archive);
        offset = 0;
        Assert.True(TarArchive.TryNext(buffer.Pointer, (ulong)archive.Length, ref offset, out var first, out _, out _));
        Assert.Equal("drivers/a/driver.manifest", first);
        Assert.False(TarArchive.TryNext(buffer.Pointer, (ulong)archive.Length, ref offset, out _, out _, out _));
    }

    // Device gets the drivers of the initrd and nothing else of it (#222).
    [Fact]
    public unsafe void SelectsMembersIntoAnArchiveOfTheirOwn()
    {
        var driver = new byte[513];
        Random.Shared.NextBytes(driver);
        var archive = Tar(("init", new byte[700]), ("drivers/a/driver.elf", driver), ("drivers", [1]), ("key", [7, 8]), ("drivers/b/empty", []), ("keys", [9]));
        using var from = new NativeBuffer(archive.Length);
        from.Write(archive);
        var length = DotOS.Processes.ArchiveSelection.Copy(from.Pointer, (ulong)archive.Length, IsWanted, null);
        using var to = new NativeBuffer((int)length);
        to.Write(new byte[length]);
        Assert.Equal(length, DotOS.Processes.ArchiveSelection.Copy(from.Pointer, (ulong)archive.Length, IsWanted, to.Pointer));

        var reader = new TarReader(new MemoryStream(new ReadOnlySpan<byte>(to.Pointer, (int)length).ToArray()));
        var found = new List<(string, byte[])>();
        while (reader.GetNextEntry() is { } entry)
        {
            var data = new MemoryStream();
            entry.DataStream?.CopyTo(data);
            found.Add((entry.Name, data.ToArray()));
        }

        Assert.Equal(["drivers/a/driver.elf", "key", "drivers/b/empty"], found.Select(each => each.Item1));
        Assert.Equal([driver, [7, 8], []], found.Select(each => each.Item2));

        static bool IsWanted(string name) => name.StartsWith("drivers/", StringComparison.Ordinal) || name == "key";

        // Nothing fits: an archive that is only its end.
        Assert.Equal(1024UL, DotOS.Processes.ArchiveSelection.Copy(from.Pointer, (ulong)archive.Length, _ => false, null));
    }

    private static byte[] Tar(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var (name, data) in files)
                writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(data) });
        }

        return stream.ToArray();
    }

    private static bool Find(byte[] archive, string name, out byte[] data)
    {
        using var buffer = new NativeBuffer(Math.Max(archive.Length, 1));
        buffer.Write(archive);
        var found = TarArchive.TryFind(buffer.Pointer, (ulong)archive.Length, name, out var at, out var size);
        data = found ? new ReadOnlySpan<byte>(at, (int)size).ToArray() : [];
        return found;
    }

    private static void FixChecksum(byte[] archive)
    {
        Encoding.ASCII.GetBytes("        ").CopyTo(archive, 148);
        var sum = 0;
        for (var i = 0; i < 512; i++)
            sum += archive[i];
        Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ").CopyTo(archive, 148);
    }
}
