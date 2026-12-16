using DotKernel.Hal.Dwarf;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class EhFrameTests
{
    private const int SectionSize = 4096;

    [Fact]
    public void FindsTheFdeThatCoversThePc()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules());
        builder.AddFde(cie, 0x1000, 0x40, Cfa.DefCfaOffset(16));
        builder.AddFde(cie, 0x1040, 0x20, Cfa.DefCfaOffset(32));
        builder.AddTerminator();
        using var section = Build(builder);
        var ehFrame = new EhFrame(section.Pointer, section.End);

        Assert.True(ehFrame.TryFind(0x1040, out var second));
        Assert.Equal(0x1040UL, second.PcBegin);
        Assert.Equal(0x1060UL, second.PcEnd);
        Assert.Equal(16UL, second.ReturnAddressRegister);
        Assert.Equal(-8L, second.DataAlignment);
        Assert.True(ehFrame.TryFind(0x103F, out var first));
        Assert.Equal(0x1000UL, first.PcBegin);
        Assert.False(ehFrame.TryFind(0x1060, out _));
        Assert.False(ehFrame.TryFind(0xFFF, out _));
    }

    [Fact]
    public void ReadsPcRelativeAddressesAndSkipsLsdaAugmentationLikeIlcOutput()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules(), augmentation: "zLR", pointerEncoding: EhFrameBuilder.PcRelSdata4);
        var section = new NativeBuffer(SectionSize);
        using var _ = section;
        var code = section.Address + 0x800;
        builder.AddFde(cie, code, 0x30, Cfa.DefCfaOffset(16), augmentationData: [0, 0, 0, 0]);
        builder.AddTerminator();
        section.Write(builder.Build(section.Address));
        var ehFrame = new EhFrame(section.Pointer, section.End);

        Assert.True(ehFrame.TryFind(code + 0x10, out var description));
        Assert.Equal(code, description.PcBegin);
        Assert.Equal(code + 0x30, description.PcEnd);
        Assert.Equal(Cfa.DefCfaOffset(16), Bytes(description.Instructions, description.InstructionsEnd));
    }

    [Fact]
    public void ReadsRecordsWithA64BitLength()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules(), extendedLength: true);
        builder.AddFde(cie, 0x2000, 0x10, [], extendedLength: true);
        using var section = Build(builder);

        Assert.True(new EhFrame(section.Pointer, section.End).TryFind(0x2008, out var description));
        Assert.Equal(0x2000UL, description.PcBegin);
    }

    [Fact]
    public void StopsAtTheTerminator()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules());
        builder.AddTerminator();
        builder.AddFde(cie, 0x3000, 0x10, []);
        using var section = Build(builder);

        Assert.False(new EhFrame(section.Pointer, section.End).TryFind(0x3000, out _));
    }

    [Fact]
    public void ARecordLongerThanTheSectionEndsTheSearch()
    {
        var builder = new EhFrameBuilder();
        builder.AddCie(Cfa.X64EntryRules());
        builder.AddRaw(new ByteWriter().U32(0x1000).U32(4).ToArray());
        var bytes = builder.Build(0);
        using var section = new NativeBuffer(bytes.Length);
        section.Write(bytes);

        Assert.False(new EhFrame(section.Pointer, section.End).TryFind(0, out _));
    }

    [Fact]
    public void ACiePointerOutsideTheSectionIsRejected()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules());
        builder.AddFde(cie, 0x4000, 0x10, [], ciePointerOverride: 0x100000);
        using var section = Build(builder);

        Assert.False(new EhFrame(section.Pointer, section.End).TryFind(0x4000, out _));
    }

    [Fact]
    public void AnFdePointingAtAnotherFdeIsRejected()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules());
        builder.AddFde(cie, 0x5000, 0x10, []);
        // The second FDE's CIE pointer lands on the first FDE, whose id field is not zero.
        builder.AddFde(cie, 0x6000, 0x10, [], ciePointerOverride: 4 + 4 + 8 + 8 + 1 + 4);
        using var section = Build(builder);

        Assert.False(new EhFrame(section.Pointer, section.End).TryFind(0x6000, out _));
    }

    [Theory]
    [InlineData("eh")]          // GCC's old augmentation, whose data cannot be skipped
    [InlineData("zRRRRRRRR")]   // longer than the parser accepts
    public void CiesWithAugmentationItCannotParseAreRejected(string augmentation)
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules(), augmentation: augmentation);
        builder.AddFde(cie, 0x7000, 0x10, []);
        using var section = Build(builder);

        Assert.False(new EhFrame(section.Pointer, section.End).TryFind(0x7000, out _));
    }

    [Theory]
    [InlineData((byte)1, true)]
    [InlineData((byte)3, true)]
    [InlineData((byte)2, false)]
    [InlineData((byte)4, false)]
    public void AcceptsOnlyCieVersionsOneAndThree(byte version, bool accepted)
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules(), version: version);
        builder.AddFde(cie, 0x8000, 0x10, []);
        using var section = Build(builder);

        Assert.Equal(accepted, new EhFrame(section.Pointer, section.End).TryFind(0x8000, out _));
    }

    private static NativeBuffer Build(EhFrameBuilder builder)
    {
        var section = new NativeBuffer(SectionSize);
        var bytes = builder.Build(section.Address);
        var trimmed = new NativeBuffer(bytes.Length);
        section.Dispose();
        trimmed.Write(builder.Build(trimmed.Address));
        return trimmed;
    }

    private static byte[] Bytes(byte* start, byte* end) => new ReadOnlySpan<byte>(start, (int)(end - start)).ToArray();
}
