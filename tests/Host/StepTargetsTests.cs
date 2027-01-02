using DotOS.Processes;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// Where a thread is after its next instruction (#194). The machine code is LLVM's: <c>llvm-mc -triple=riscv64 -mattr=+m,+a,+f,+d,+c</c>
/// and <c>-triple=aarch64 -mattr=+lse</c>, of the text beside it. Distances are those the text gives.
/// </summary>
public sealed class StepTargetsTests
{
    private const ulong Pc = 0x1000_0000;
    private const ulong A3 = 0x2000_0001;

    // a0 is below a1 as a signed number and above it as an unsigned one.
    private static readonly ulong[] Registers = Values();

    [Theory]
    [InlineData("addi a0, a0, 1", "13051500", 4L)]
    [InlineData("c.addi a0, 1", "0505", 2L)]
    [InlineData("jal x0, .+2048", "6F001000", 2048L)]
    [InlineData("jal ra, .-1048576", "EF000080", -1048576L)]
    [InlineData("jal x0, .+349526", "6F506555", 349526L)]
    [InlineData("c.j .+2046", "FDAF", 2046L)]
    [InlineData("c.j .-2048", "01B0", -2048L)]
    [InlineData("c.j .+682", "6DA4", 682L)]
    [InlineData("c.j .-686", "89BB", -686L)]
    [InlineData("beq a0, a1, .+4094", "E30FB57E", 4L)]
    [InlineData("bne a0, a1, .+4094", "E31FB57E", 4094L)]
    [InlineData("bne a0, a1, .-4096", "6310B580", -4096L)]
    [InlineData("bne a0, a1, .+1366", "631BB554", 1366L)]
    [InlineData("blt a0, a1, .+16", "6348B500", 16L)]
    [InlineData("bltu a0, a1, .+16", "6368B500", 4L)]
    [InlineData("bge a0, a1, .+16", "6358B500", 4L)]
    [InlineData("bgeu a0, a1, .+16", "6378B500", 16L)]
    [InlineData("beq zero, zero, .+12", "63060000", 12L)]
    [InlineData("c.beqz a0, .+254", "7DCD", 2L)]
    [InlineData("c.bnez a0, .-256", "01F1", -256L)]
    [InlineData("c.beqz a2, .+170", "4DC6", 170L)]
    [InlineData("c.beqz a2, .-86", "4DD6", -86L)]
    [InlineData("c.ebreak", "0290", 2L)]
    [InlineData("ecall", "73000000", 4L)]
    public void RiscVGoesToTheNextInstructionOrWhereItJumps(string text, string code, long distance) =>
        Assert.Equal((text, [Pc + (ulong)distance]), (text, RiscV(code)), Same);

    [Theory]
    [InlineData("jalr ra, 16(a3)", "E7800601", A3 + 15)]
    [InlineData("jalr zero, -1(a3)", "6780F6FF", A3 - 1)]
    [InlineData("c.jr a3", "8286", A3 - 1)]
    [InlineData("c.jalr a3", "8296", A3 - 1)]
    public void RiscVGoesWhereTheRegisterSaysWithoutItsLowestBit(string text, string code, ulong target) =>
        Assert.Equal((text, [target]), (text, RiscV(code)), Same);

    [Theory]
    [InlineData("lr.w; bne to after the loop; sc.w; c.bnez back; ret", "2FA505166315C500AFA6E51AF5FA8280", new ulong[] { 12, 14 })]
    [InlineData("lr.d; c.add; sc.d; bnez back", "2FB505103295AFB6A518FDFA", new ulong[] { 10 })]
    [InlineData("lr.w; j; sc.w: no sequence", "2FA505106F008000AFA6E518", new ulong[] { 4 })]
    [InlineData("lr.w with nothing after it", "2FA50516", new ulong[] { 4 })]
    public void AReservedLoadGoesWithItsStore(string text, string code, ulong[] distances) =>
        Assert.Equal((text, [.. distances.Select(d => Pc + d)]), (text, RiscV(code)), Same);

    [Theory]
    [InlineData("ldaxr; cmp; b.ne to after the loop; stlxr; cbnz back; ret", "20FC5F881F00026B6100005424FC038883FFFF35C0035FD6", new ulong[] { 16, 20 })]
    [InlineData("ldaxp; cbz and tbnz to after the loop; stlxp; cbnz back", "20947FC8800000B4850040B7249823C883FFFF351F2003D5C0035FD6", new ulong[] { 16, 20, 24 })]
    [InlineData("ldxr; three ways out; stxr: stepped by the CPU", "207C5FC8000200B4250200B4460200B4247C03C8", new ulong[0])]
    [InlineData("ldxr; ret; stxr: no sequence", "207C5FC8C0035FD6247C03C8", new ulong[0])]
    [InlineData("casp x0, x1, x2, x3, [x4]; stxr", "827C2048247C03C8", new ulong[0])]
    [InlineData("caspa w0, w1, w2, w3, [x4]; stxr", "827C6008247C03C8", new ulong[0])]
    [InlineData("ldr x0, [x1]; stxr", "200040F9247C03C8", new ulong[0])]
    [InlineData("ldar x0, [x1]; stxr", "20FCDFC8247C03C8", new ulong[0])]
    [InlineData("stxr", "247C03C8", new ulong[0])]
    public void Arm64LeavesAllButAnExclusiveLoadToTheCpu(string text, string code, ulong[] distances)
    {
        var targets = new StepTargets();
        targets.FindArm64(Convert.FromHexString(code), Pc);
        Assert.Equal((text, [.. distances.Select(d => Pc + d)]), (text, All(targets)), Same);
    }

    [Theory]
    [InlineData("")]
    [InlineData("13")]
    [InlineData("1305")]        // half of an instruction
    public void CodeThatCannotBeReadHasNoTarget(string code)
    {
        Assert.Empty(RiscV(code));
        var targets = new StepTargets();
        targets.FindArm64(Convert.FromHexString(code), Pc);
        Assert.Equal(0, targets.Count);
    }

    [Fact]
    public void NoCodeMakesItReadPastItsEnd()
    {
        var random = new Random(194);
        var code = new byte[StepTargets.CodeBytes];
        for (var i = 0; i < 200_000; i++)
        {
            random.NextBytes(code);
            if (random.Next(2) == 0)
                Convert.FromHexString(random.Next(2) == 0 ? "2FA50516" : "20FC5F88").CopyTo(code, 0);      // lr.w, ldaxr
            var length = random.Next(code.Length + 1);
            var targets = new StepTargets();
            targets.FindRiscV(code.AsSpan(0, length), Pc, Registers);
            Assert.InRange(targets.Count, length < 4 ? 0 : 1, StepTargets.Most);
            targets = new StepTargets();
            targets.FindArm64(code.AsSpan(0, length), Pc);
            Assert.InRange(targets.Count, 0, StepTargets.Most);
        }
    }

    private static bool Same((string Text, ulong[] Targets) a, (string Text, ulong[] Targets) b) => a.Targets.SequenceEqual(b.Targets);

    private static ulong[] RiscV(string code)
    {
        var targets = new StepTargets();
        targets.FindRiscV(Convert.FromHexString(code), Pc, Registers);
        return All(targets);
    }

    private static ulong[] All(StepTargets targets) => [.. Enumerable.Range(0, targets.Count).Select(i => targets[i])];

    private static ulong[] Values()
    {
        var registers = new ulong[36];
        registers[0] = 99;              // x0 is 0 whatever is in its place
        registers[10] = unchecked((ulong)-5L);
        registers[11] = 7;
        registers[13] = A3;
        return registers;
    }
}
