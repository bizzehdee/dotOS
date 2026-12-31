using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Limine;
using DotOS.Boot.PiShim;
using DotOS.Tests.Host.Infrastructure;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>The parts of the Raspberry Pi's boot shim (#128) that need no Raspberry Pi: what is where, the kernel's place, and the answers it gets.</summary>
public sealed unsafe class PiShimTests
{
    private const ulong Slide = 0x1234_0000;

    [Fact]
    public void WhatIsTakenIsCutOutOfTheMemoryInOrder()
    {
        var layout = default(MemoryLayout);
        layout.AddUsable(0, 0x10_0000);
        layout.Take(0x4_0010, 0x20, MemoryMapEntryType.BootloaderReclaimable);
        layout.Take(0, 0x1000, MemoryMapEntryType.Reserved);

        Assert.Equal(
            [
                (0UL, 0x1000UL, MemoryMapEntryType.Reserved),
                (0x1000UL, 0x3_F000UL, MemoryMapEntryType.Usable),
                (0x4_0000UL, 0x1000UL, MemoryMapEntryType.BootloaderReclaimable),
                (0x4_1000UL, 0xB_F000UL, MemoryMapEntryType.Usable),
            ],
            Entries(layout));
    }

    [Fact]
    public void NeighboursOfOneKindAreOneAndTheLaterWins()
    {
        var layout = default(MemoryLayout);
        layout.AddUsable(0x1000, 0x8000);
        layout.AddUsable(0x9000, 0x1000);
        layout.Take(0x2000, 0x3000, MemoryMapEntryType.Reserved);
        layout.Take(0x4000, 0x2000, MemoryMapEntryType.BootloaderReclaimable);
        layout.Take(0x6000, 0x1000, MemoryMapEntryType.BootloaderReclaimable);
        // Outside of any memory: a framebuffer.
        layout.Take(0x10_0000, 0x1000, MemoryMapEntryType.Framebuffer);

        Assert.Equal(
            [
                (0x1000UL, 0x1000UL, MemoryMapEntryType.Usable),
                (0x2000UL, 0x2000UL, MemoryMapEntryType.Reserved),
                (0x4000UL, 0x3000UL, MemoryMapEntryType.BootloaderReclaimable),
                (0x7000UL, 0x3000UL, MemoryMapEntryType.Usable),
                (0x10_0000UL, 0x1000UL, MemoryMapEntryType.Framebuffer),
            ],
            Entries(layout));
    }

    [Fact]
    public void OnlyWholePagesAreUsable()
    {
        var layout = default(MemoryLayout);
        layout.AddUsable(0x1001, 0x2FFF);
        layout.AddUsable(0x5001, 0x1000);
        layout.AddUsable(0xFFFF_FFFF_FFFF_F800, ulong.MaxValue);

        Assert.Equal([(0x2000UL, 0x2000UL, MemoryMapEntryType.Usable)], Entries(layout));
    }

    [Fact]
    public void AllocationsComeFromTheTopAlignedAndNeverFromAddressZero()
    {
        var layout = default(MemoryLayout);
        layout.AddUsable(0, 0x3000);
        layout.AddUsable(0x1_0000, 0x9000);

        Assert.True(layout.TryAllocate(0x800, 1, MemoryMapEntryType.BootloaderReclaimable, out var top));
        Assert.True(layout.TryAllocate(0x2000, 0x8000, MemoryMapEntryType.ExecutableAndModules, out var aligned));
        Assert.Equal((0x1_8000UL, 0x1_0000UL), (top, aligned));
        Assert.False(layout.TryAllocate(0x7000, 0x1000, MemoryMapEntryType.Reserved, out _));
        Assert.False(layout.TryAllocate(0x3000, 0x8000, MemoryMapEntryType.Reserved, out _));
    }

    [Fact]
    public void AMapThatIsTooLongSaysSo()
    {
        var layout = default(MemoryLayout);
        for (var i = 0; i < MemoryLayout.MaxEntries; i++)
            layout.AddUsable((ulong)i * 0x2000, 0x1000);
        Assert.False(layout.IsFull);

        layout.AddUsable(0x100_0000, 0x1000);
        Assert.True(layout.IsFull);
    }

    [Fact]
    public void TheKernelIsLaidOutAndRelocated()
    {
        var file = Kernel();
        using var buffer = new NativeBuffer(file.Length);
        buffer.Write(file);
        Assert.True(KernelImage.TryRead(buffer.Pointer, (ulong)file.Length, out var image));
        Assert.Equal((0UL, 0x3000UL, 0x1000UL), (image.First, image.SpanBytes, image.Alignment));

        using var loaded = new NativeBuffer((int)image.SpanBytes);
        new Span<byte>(loaded.Pointer, loaded.Size).Fill(0xCC);
        Assert.True(image.TryLoad(loaded.Pointer, Slide));

        Assert.Equal(PieImageBuilder.CodeAddress + Slide, image.EntryAt(Slide));
        for (var i = 0; i < 3; i++)
            Assert.Equal(PieImageBuilder.CodeAddress + (ulong)i + Slide, ((ulong*)(loaded.Pointer + PieImageBuilder.TargetAddress))[i]);
        // .bss: past what the file has.
        Assert.Equal(0, loaded.Pointer[PieImageBuilder.DataAddress + 0xFFF]);

        List<(ulong, ulong, PageFlags)> segments = [];
        for (var i = 0; image.TryGetSegment(i, out var offset, out var bytes, out var flags); i++)
            segments.Add((offset, bytes, flags));
        Assert.Equal(
            [(0UL, 0x1000UL, PageFlags.Read), (0x1000UL, 0x1000UL, PageFlags.Read | PageFlags.Execute), (0x2000UL, 0x1000UL, PageFlags.Read | PageFlags.Write)],
            segments);
    }

    public static TheoryData<string, int, byte[]> Damage => new()
    {
        { "not an ELF", 0, [0] },
        { "another machine", 18, [62] },
        { "not position independent", 16, [2] },
        { "program headers past the end", 32, [0, 0, 0, 1] },
        { "an entry outside of it", 24, [0, 0, 0, 1] },
        { "a segment past the end of the file", PieImageBuilder.ProgramHeader(PieImageBuilder.LoadCode) + 8, [0, 0x30, 0, 1] },
        { "code that can be written", PieImageBuilder.ProgramHeader(PieImageBuilder.LoadCode) + 4, [7] },
        { "segments out of order", PieImageBuilder.ProgramHeader(PieImageBuilder.LoadData) + 16, [0, 0, 0, 0] },
        { "more in the file than in memory", PieImageBuilder.ProgramHeader(PieImageBuilder.LoadCode) + 40, [1, 0] },
        { "an alignment that is none", PieImageBuilder.ProgramHeader(PieImageBuilder.LoadCode) + 48, [3] },
    };

    [Theory]
    [MemberData(nameof(Damage))]
    public void ADamagedKernelIsRefused(string damage, int at, byte[] bytes)
    {
        var file = Kernel();
        bytes.CopyTo(file, at);
        using var buffer = new NativeBuffer(file.Length);
        buffer.Write(file);

        Assert.False(KernelImage.TryRead(buffer.Pointer, (ulong)file.Length, out _), damage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARelocationOfAnotherKindOrOutsideTheKernelIsRefused(bool isOutside)
    {
        var file = Kernel();
        PieImageBuilder.WriteRelocation(file, 1, isOutside ? 0x2FFC : PieImageBuilder.TargetAddress, isOutside ? 1027u : 257u, 0);
        using var buffer = new NativeBuffer(file.Length);
        buffer.Write(file);
        using var loaded = new NativeBuffer(0x3000);

        Assert.True(KernelImage.TryRead(buffer.Pointer, (ulong)file.Length, out var image));
        Assert.False(image.TryLoad(loaded.Pointer, Slide));
    }

    [Fact]
    public void TheRequestsAreFoundByTheirMarkAndAnswered()
    {
        using var loaded = new NativeBuffer(0x3000);
        new Span<byte>(loaded.Pointer, loaded.Size).Clear();
        ulong[] words = [0xF6B8_F4B3_9DE7_D1AE, 0xFAB9_1A69_40FC_B9CF, 0x785C_6ED0_15D3_E316, 0x181E_920A_7852_B9D9, 0xF956_2B2D_5C95_A6C8, 0x6A7B_3849_4453_6BDC, 6];
        for (var i = 0; i < words.Length; i++)
            loaded.WriteU64(0x2010 + i * 8, words[i]);
        var file = Kernel();
        using var buffer = new NativeBuffer(file.Length);
        buffer.Write(file);
        Assert.True(KernelImage.TryRead(buffer.Pointer, (ulong)file.Length, out var image));
        Assert.True(image.TryFindRequests(loaded.Pointer, out var requests));
        Assert.Equal((nint)loaded.Pointer + 0x2030, (nint)requests);

        // Here the direct map is where memory is.
        using var memory = new NativeBuffer((int)Answers.Bytes);
        var answers = new Answers(memory.Address, 0);
        var layout = default(MemoryLayout);
        layout.AddUsable(0x1000, 0x2000);
        layout.Take(0x2000, 0x1000, MemoryMapEntryType.Reserved);
        var cpus = default(CpuList);
        cpus.Add(answers.NewCpu(0), 0, 0);
        cpus.Add(answers.NewCpu(1), 0xE0, 0);
        answers.Kernel(requests, default, buffer.Pointer, (ulong)file.Length);
        answers.Initrd(requests, 0x5000, 0x123);
        answers.Framebuffer(requests, new Framebuffer { Address = 0x9000, Bytes = 0x1000, Width = 16, Height = 8, Pitch = 64, IsRedFirst = false });
        answers.FirmwareType(requests);
        answers.Cpus(requests, cpus, 0x8000_0000);
        answers.MemoryMap(requests, layout);
        answers.BaseRevision(requests);

        Assert.False(answers.IsFull);
        Assert.True(requests->BaseRevision.IsSupported);
        Assert.Equal(FirmwareKind.RaspberryPi, requests->FirmwareType.Response->FirmwareType);
        Assert.Equal((ulong)file.Length, requests->ExecutableFile.Response->ExecutableFile->Size);
        var module = requests->Module.Response->Modules[0];
        Assert.Equal((0x5000UL, 0x123UL, "initrd"), ((ulong)module->Address, module->Size, Marshal.PtrToStringAnsi((nint)module->String)));
        var screen = requests->Framebuffer.Response->Framebuffers[0];
        Assert.Equal((0x9000UL, 16UL, 8UL, 64UL, 32), (screen->Address, screen->Width, screen->Height, screen->Pitch, screen->BitsPerPixel));
        Assert.Equal((16, 8, 0), (screen->RedMaskShift, screen->GreenMaskShift, screen->BlueMaskShift));

        // limine_mp_response and limine_mp_info for aarch64, as Arm64Smp reads them.
        var response = (ulong*)requests->Mp.Response;
        Assert.Equal((0UL, 2UL), (response[2], response[3]));
        Assert.Equal((0UL, 1UL), (((ulong**)response[4])[0][1], ((ulong**)response[4])[1][1]));

        var map = requests->MemoryMap.Response;
        Assert.Equal(2UL, map->EntryCount);
        Assert.Equal((0x1000UL, 0x1000UL, MemoryMapEntryType.Usable), (map->Entries[0]->Base, map->Entries[0]->Length, map->Entries[0]->Type));
        Assert.Equal((0x2000UL, 0x1000UL, MemoryMapEntryType.Reserved), (map->Entries[1]->Base, map->Entries[1]->Length, map->Entries[1]->Type));
    }

    [Fact]
    public void ThereIsRoomToAnswerWithTheLongestMap()
    {
        using var memory = new NativeBuffer((int)Answers.Bytes);
        var answers = new Answers(memory.Address, 0);
        var requests = default(Requests);
        var layout = default(MemoryLayout);
        for (var i = 0; i < MemoryLayout.MaxEntries; i++)
            layout.AddUsable((ulong)i * 0x2000, 0x1000);
        answers.MemoryMap(&requests, layout);
        answers.Initrd(&requests, 0x5000, 1);
        answers.Kernel(&requests, default, null, 1);
        answers.Framebuffer(&requests, default);
        Assert.False(answers.IsFull);

        for (var i = 0; i < 4; i++)
            answers.MemoryMap(&requests, layout);
        Assert.True(answers.IsFull);
    }

    /// <summary>A Raspberry Pi 3's: what is on the bus at 0x7E000000 is at 0x3F000000 for the CPU, and the CPUs' own things are where they say.</summary>
    [Fact]
    public void RegistersAreFoundThroughTheRangesOfTheirBus()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("").Cell("#address-cells", 1).Cell("#size-cells", 1)
                .BeginNode("soc").Cell("#address-cells", 1).Cell("#size-cells", 1)
                    .Property("ranges", Cells(0x7E00_0000, 0x3F00_0000, 0x0100_0000, 0x4000_0000, 0x4000_0000, 0x1000))
                    .BeginNode("serial@7e201000").Strings("compatible", "arm,pl011").Property("reg", Cells(0x7E20_1000, 0x200)).EndNode()
                    .BeginNode("local@40000000").Strings("compatible", "local").Property("reg", Cells(0x4000_0000, 0x100)).EndNode()
                    .BeginNode("far@7efffff0").Strings("compatible", "across-the-end").Property("reg", Cells(0x7EFF_FFF0, 0x20)).EndNode()
                    .BeginNode("i2c").Cell("#address-cells", 1).Cell("#size-cells", 0)
                        .BeginNode("clock@68").Strings("compatible", "behind-another-bus").Property("reg", Cells(0x68)).EndNode()
                    .EndNode()
                    .BeginNode("same").Cell("#address-cells", 1).Cell("#size-cells", 1).Property("ranges", [])
                        .BeginNode("deep@7e000000").Strings("compatible", "deep").Property("reg", Cells(0x7E00_0000, 0x10)).EndNode()
                    .EndNode()
                .EndNode()
                .BeginNode("top@1000").Strings("compatible", "top").Property("reg", Cells(0x1000, 0x10)).EndNode()
            .EndNode()
            .Build();
        using var buffer = new NativeBuffer(blob.Length);
        buffer.Write(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));

        foreach (var (name, expected) in (ReadOnlySpan<(string, ulong)>)[("arm,pl011", 0x3F20_1000), ("local", 0x4000_0000), ("deep", 0x3F00_0000), ("top", 0x1000)])
        {
            Assert.True(tree.TryFindRegisters(name, 0, out _, out var address, out _), name);
            Assert.Equal(expected, address);
        }

        Assert.False(tree.TryFindRegisters("across-the-end", 0, out _, out _, out _));
        Assert.False(tree.TryFindRegisters("behind-another-bus", 0, out _, out _, out _));
        Assert.False(tree.TryFindRegisters("arm,pl011", 1, out _, out _, out _));
        Assert.True(tree.TryGetRoot(out var root));
        Assert.True(tree.TryGetChild(root, 1, out var second, out _));
        Assert.True(tree.TryGetProperty(second, "compatible", out var compatible, out _));
        Assert.Equal("top", Encoding.ASCII.GetString(compatible, 3));
    }

    [Fact]
    public void MemoryReservationsAreReadUpToTheEmptyOne()
    {
        // The builder has none: this blob is a header and the reservations, with empty blocks behind them.
        var blob = new byte[40 + 48];
        uint[] header = [0xD00D_FEED, (uint)blob.Length, 88, 88, 40, 17, 16, 0, 0, 0];
        for (var i = 0; i < header.Length; i++)
            BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(i * 4), header[i]);
        BinaryPrimitives.WriteUInt64BigEndian(blob.AsSpan(48), 0x1000);
        BinaryPrimitives.WriteUInt64BigEndian(blob.AsSpan(56), 0x3B40_0000);
        BinaryPrimitives.WriteUInt64BigEndian(blob.AsSpan(64), 0x4C0_0000);
        using var buffer = new NativeBuffer(blob.Length);
        buffer.Write(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));

        Assert.True(tree.TryGetReservation(0, out var address, out var size));
        Assert.Equal((0UL, 0x1000UL), (address, size));
        Assert.True(tree.TryGetReservation(1, out address, out size));
        Assert.Equal((0x3B40_0000UL, 0x4C0_0000UL), (address, size));
        Assert.False(tree.TryGetReservation(2, out _, out _));
        Assert.False(tree.TryGetReservation(3, out _, out _));
    }

    [Theory]
    [InlineData("dk.system={0}")]
    [InlineData("coherent_pool=1M dk.test-exit dk.system={0} rootwait")]
    [InlineData("dk.system=nonsense dk.system={0}")]
    public void TheCommandLineNamesTheSystemsVolume(string line)
    {
        var volume = Guid.NewGuid();
        foreach (var text in new[] { volume.ToString("D"), volume.ToString("D").ToUpperInvariant() })
            Assert.Equal(volume.ToByteArray(), Volume(string.Format(line, text)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("dk.system=")]
    [InlineData("dk.system=01234567-89ab-cdef-0123-456789abcde")]
    [InlineData("dk.system=01234567-89ab-cdef-0123-456789abcdef0")]
    [InlineData("dk.system=01234567-89ab-cdef-0123-456789abcdeg")]
    [InlineData("dk.system=0123456789-ab-cdef-0123-456789abcdef")]
    [InlineData("xdk.system=01234567-89ab-cdef-0123-456789abcdef")]
    public void ACommandLineWithoutAWholeOneNamesNone(string line) => Assert.Null(Volume(line));

    private static byte[]? Volume(string line)
    {
        var text = Encoding.ASCII.GetBytes(line + "\0");
        var guid = new byte[16];
        fixed (byte* from = text, to = guid)
        {
            if (SystemVolume.TryRead(from, (uint)text.Length, to))
                return guid;
        }

        Assert.All(guid, value => Assert.Equal(0, value));
        return null;
    }

    private static byte[] Kernel() => new PieImageBuilder { Machine = 183, RelativeType = 1027 }.Build();

    private static byte[] Cells(params uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), values[i]);
        return bytes;
    }

    private static List<(ulong, ulong, MemoryMapEntryType)> Entries(MemoryLayout layout)
    {
        List<(ulong, ulong, MemoryMapEntryType)> entries = [];
        for (var i = 0; i < layout.Count; i++)
            entries.Add((layout[i].Base, layout[i].Length, layout[i].Type));
        return entries;
    }
}
