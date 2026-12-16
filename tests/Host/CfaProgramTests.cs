using DotKernel.Hal.Dwarf;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class CfaProgramTests
{
    private const ulong Start = 0x1000;

    // push %rbp; mov %rsp,%rbp; …: the CFA moves to rsp+16, rbp is saved, then the CFA follows rbp.
    private static readonly byte[] FramePointerPrologue = Cfa.Join(
        Cfa.AdvanceLoc(1), Cfa.DefCfaOffset(16), Cfa.Offset(Cfa.Rbp, 2),
        Cfa.AdvanceLoc(3), Cfa.DefCfaRegister(Cfa.Rbp));

    [Theory]
    [InlineData(0x0UL, Cfa.Rsp, 8L, false)]
    [InlineData(0x1UL, Cfa.Rsp, 16L, true)]
    [InlineData(0x3UL, Cfa.Rsp, 16L, true)]
    [InlineData(0x4UL, Cfa.Rbp, 16L, true)]
    [InlineData(0x30UL, Cfa.Rbp, 16L, true)]
    public void TheRowAtAPcReflectsEveryAdvanceUpToIt(ulong offset, byte cfaRegister, long cfaOffset, bool rbpSaved)
    {
        using var run = Run(FramePointerPrologue, Start + offset);

        Assert.True(run.Succeeded);
        Assert.Equal(cfaRegister, run.Row.CfaRegister);
        Assert.Equal(cfaOffset, run.Row.CfaOffset);
        Assert.Equal(RegisterRule.Offset, run.Row.GetRule(Cfa.ReturnAddress));
        Assert.Equal(-8L, run.Row.GetOperand(Cfa.ReturnAddress));
        Assert.Equal(rbpSaved ? RegisterRule.Offset : RegisterRule.SameValue, run.Row.GetRule(Cfa.Rbp));
        if (rbpSaved)
            Assert.Equal(-16L, run.Row.GetOperand(Cfa.Rbp));
    }

    [Fact]
    public void RestoreStateReturnsToTheRememberedRowAfterAnEpilogue()
    {
        var program = Cfa.Join(
            FramePointerPrologue,
            Cfa.AdvanceLoc(8), Cfa.RememberState(), Cfa.DefCfa(Cfa.Rsp, 8), Cfa.Restore(Cfa.Rbp),
            Cfa.AdvanceLoc(1), Cfa.RestoreState());

        using var epilogue = Run(program, Start + 12);
        using var after = Run(program, Start + 13);

        Assert.Equal(Cfa.Rsp, epilogue.Row.CfaRegister);
        Assert.Equal(8L, epilogue.Row.CfaOffset);
        Assert.Equal(RegisterRule.SameValue, epilogue.Row.GetRule(Cfa.Rbp));
        Assert.Equal(Cfa.Rbp, after.Row.CfaRegister);
        Assert.Equal(16L, after.Row.CfaOffset);
        Assert.Equal(RegisterRule.Offset, after.Row.GetRule(Cfa.Rbp));
    }

    [Fact]
    public void LongAdvancesAndArgsSizeAreHandled()
    {
        var program = Cfa.Join(Cfa.GnuArgsSize(16), Cfa.Nop(), Cfa.AdvanceLoc2(0x300), Cfa.DefCfaOffset(48));

        using var before = Run(program, Start + 0x2FF);
        using var after = Run(program, Start + 0x300);

        Assert.Equal(8L, before.Row.CfaOffset);
        Assert.Equal(48L, after.Row.CfaOffset);
    }

    [Fact]
    public void SignedFactoredOffsetsUseTheDataAlignment()
    {
        using var run = Run(Cfa.OffsetExtendedSf(3, 3), Start);

        Assert.True(run.Succeeded);
        Assert.Equal(RegisterRule.Offset, run.Row.GetRule(3));
        Assert.Equal(-24L, run.Row.GetOperand(3));
    }

    [Fact]
    public void MoreRememberedStatesThanTheStackHoldsFail()
    {
        var program = Enumerable.Repeat(Cfa.RememberState(), UnwindWorkspace.StateStackDepth + 1).SelectMany(x => x).ToArray();

        using var run = Run(program, Start);

        Assert.False(run.Succeeded);
    }

    [Fact]
    public void RestoringAnEmptyStateStackFails()
    {
        using var run = Run(Cfa.RestoreState(), Start);

        Assert.False(run.Succeeded);
    }

    [Fact]
    public void ExpressionsAreRejected()
    {
        using var run = Run(Cfa.DefCfaExpression(), Start);

        Assert.False(run.Succeeded);
    }

    [Fact]
    public void RegistersBeyondTheTableAreRejected()
    {
        using var run = Run(Cfa.OffsetExtendedSf(CallFrameRow.RegisterCapacity, 1), Start);

        Assert.False(run.Succeeded);
    }

    [Fact]
    public void ATruncatedInstructionFails()
    {
        using var run = Run([0x0C, 0x07], Start);

        Assert.False(run.Succeeded);
    }

    private static ProgramRun Run(byte[] fdeInstructions, ulong pc)
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules());
        builder.AddFde(cie, Start, 0x1000, fdeInstructions);
        return new ProgramRun(builder, pc);
    }

    private sealed class ProgramRun : IDisposable
    {
        private readonly NativeBuffer _section;
        private readonly NativeBuffer _workspace = new(sizeof(UnwindWorkspace));

        public ProgramRun(EhFrameBuilder builder, ulong pc)
        {
            var size = builder.Build(0).Length;
            _section = new NativeBuffer(size);
            _section.Write(builder.Build(_section.Address));
            Assert.True(new EhFrame(_section.Pointer, _section.End).TryFind(pc, out var description));
            var workspace = (UnwindWorkspace*)_workspace.Pointer;
            Succeeded = CfaProgram.TryRun(description, pc, workspace);
            Row = workspace->Current;
        }

        public bool Succeeded { get; }

        public CallFrameRow Row { get; }

        public void Dispose()
        {
            _section.Dispose();
            _workspace.Dispose();
        }
    }
}
