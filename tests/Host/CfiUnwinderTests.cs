using DotKernel.Hal.Dwarf;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// Unwinding a synthetic x86-64 stack: leaf() was called by middle(), which was called by outer(), whose
/// return address is undefined. middle() keeps a frame pointer.
/// </summary>
public sealed unsafe class CfiUnwinderTests : IDisposable
{
    private const ulong Leaf = 0x1000;
    private const ulong Middle = 0x2000;
    private const ulong Outer = 0x3000;
    private const int StackSize = 256;

    private readonly NativeBuffer _section;
    private readonly NativeBuffer _stack = new(StackSize);
    private readonly NativeBuffer _registers = new(sizeof(UnwindRegisters));
    private readonly NativeBuffer _workspace = new(sizeof(UnwindWorkspace));

    public CfiUnwinderTests()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.X64EntryRules());
        builder.AddFde(cie, Leaf, 0x100, []);
        builder.AddFde(cie, Middle, 0x100, Cfa.Join(Cfa.AdvanceLoc(1), Cfa.DefCfaOffset(16), Cfa.Offset(Cfa.Rbp, 2)));
        builder.AddFde(cie, Outer, 0x100, Cfa.Undefined(Cfa.ReturnAddress));
        var size = builder.Build(0).Length;
        _section = new NativeBuffer(size);
        _section.Write(builder.Build(_section.Address));
    }

    private ulong StackLow => _stack.Address;

    private ulong StackHigh => _stack.Address + StackSize;

    private UnwindRegisters* Registers => (UnwindRegisters*)_registers.Pointer;

    private EhFrame EhFrame => new(_section.Pointer, _section.End);

    [Fact]
    public void WalksEveryFrameToTheOutermost()
    {
        // leaf's frame at offset 64: its return address into middle. middle's frame above it: saved
        // rbp, then the return address into outer.
        _stack.WriteU64(64, Middle + 0x20);
        _stack.WriteU64(72, 0xBB);
        _stack.WriteU64(80, Outer + 0x10);
        SetRegisters(pc: Leaf + 4, rsp: StackLow + 64, rbp: 0xAA);

        Assert.Equal(UnwindResult.Stepped, Step(Leaf + 4));
        Assert.Equal(Middle + 0x20, Registers->Values[Cfa.ReturnAddress]);
        Assert.Equal(StackLow + 72, Registers->Values[Cfa.Rsp]);
        Assert.Equal(0xAAUL, Registers->Values[Cfa.Rbp]);

        Assert.Equal(UnwindResult.Stepped, Step(Middle + 0x1F));
        Assert.Equal(Outer + 0x10, Registers->Values[Cfa.ReturnAddress]);
        Assert.Equal(StackLow + 88, Registers->Values[Cfa.Rsp]);
        Assert.Equal(0xBBUL, Registers->Values[Cfa.Rbp]);

        Assert.Equal(UnwindResult.Ended, Step(Outer + 0xF));
    }

    [Fact]
    public void APcWithoutAnFdeIsReported()
    {
        SetRegisters(pc: 0x9000, rsp: StackLow + 64, rbp: 0);

        Assert.Equal(UnwindResult.NoFrameInformation, Step(0x9000));
    }

    [Fact]
    public void ACfaAboveTheStackFails()
    {
        SetRegisters(pc: Leaf, rsp: StackHigh, rbp: 0);

        Assert.Equal(UnwindResult.Failed, Step(Leaf));
        Assert.Equal(StackHigh, Registers->Values[Cfa.Rsp]);
    }

    [Fact]
    public void ASavedRegisterOutsideTheStackFails()
    {
        SetRegisters(pc: Leaf, rsp: StackLow - 8, rbp: 0);

        Assert.Equal(UnwindResult.Failed, Step(Leaf));
    }

    [Fact]
    public void AMisalignedSlotFails()
    {
        SetRegisters(pc: Leaf, rsp: StackLow + 61, rbp: 0);

        Assert.Equal(UnwindResult.Failed, Step(Leaf));
    }

    [Fact]
    public void AStackPointerThatDoesNotRiseFails()
    {
        var builder = new EhFrameBuilder();
        var cie = builder.AddCie(Cfa.Join(Cfa.DefCfa(Cfa.Rsp, 0), Cfa.Offset(Cfa.ReturnAddress, 0)));
        builder.AddFde(cie, Leaf, 0x100, []);
        var size = builder.Build(0).Length;
        using var section = new NativeBuffer(size);
        section.Write(builder.Build(section.Address));
        SetRegisters(pc: Leaf, rsp: StackLow + 64, rbp: 0);

        var result = CfiUnwinder.Step(new EhFrame(section.Pointer, section.End), Registers, Leaf, Cfa.Rsp,
            StackLow, StackHigh, (UnwindWorkspace*)_workspace.Pointer);

        Assert.Equal(UnwindResult.Failed, result);
    }

    [Fact]
    public void ReadsOnlyInsideTheStack()
    {
        Assert.True(CfiUnwinder.TryReadStack(StackLow, StackLow, StackHigh, out _));
        Assert.True(CfiUnwinder.TryReadStack(StackHigh - 8, StackLow, StackHigh, out _));
        Assert.False(CfiUnwinder.TryReadStack(StackHigh, StackLow, StackHigh, out _));
        Assert.False(CfiUnwinder.TryReadStack(StackLow - 8, StackLow, StackHigh, out _));
        Assert.False(CfiUnwinder.TryReadStack(StackLow + 4, StackLow, StackHigh, out _));
        Assert.False(CfiUnwinder.TryReadStack(ulong.MaxValue - 7, StackLow, ulong.MaxValue, out _));
    }

    public void Dispose()
    {
        _section.Dispose();
        _stack.Dispose();
        _registers.Dispose();
        _workspace.Dispose();
    }

    private UnwindResult Step(ulong lookupPc) =>
        CfiUnwinder.Step(EhFrame, Registers, lookupPc, Cfa.Rsp, StackLow, StackHigh, (UnwindWorkspace*)_workspace.Pointer);

    private void SetRegisters(ulong pc, ulong rsp, ulong rbp)
    {
        *Registers = default;
        Registers->Values[Cfa.ReturnAddress] = pc;
        Registers->Values[Cfa.Rsp] = rsp;
        Registers->Values[Cfa.Rbp] = rbp;
    }
}
