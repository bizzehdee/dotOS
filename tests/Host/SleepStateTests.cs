using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Sleep;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>The firmware's sleep states and the methods around a sleep (#68), and the search for S5 without its code.</summary>
public sealed class SleepStateTests
{
    private readonly AmlTestHost _host = new();
    private readonly List<string> _log = [];

    private SleepStates Read(params byte[][] body)
    {
        var table = Dsdt(body);
        var interpreter = new AmlInterpreter(_host);
        interpreter.Load(table);
        return new SleepStates(interpreter, [table], _log.Add);
    }

    private static string Show(SleepStates states, byte state)
    {
        var status = states.Type(state, out var type);
        return status == Status.Ok ? $"{type.A}/{type.B}" : status.ToString();
    }

    // ---- The states ---------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryFormOfAStateIsRead()
    {
        var states = Read(
            Named("_S1", Package(Int(0x0201))),
            Named("_S2", Package(Int(3), Int(4))),
            Method("_S3", 0, Return(Package(Int(5), Int(6), Zero, Zero))),
            Named("VAL0", Int(7)),
            Named("_S5", Package(N("VAL0"), N("VAL0"), Zero, Zero)));
        Assert.Equal(["1/2", "3/4", "5/6", "NotFound", "7/7"], Enumerable.Range(1, 5).Select(state => Show(states, (byte)state)));
        Assert.Equal(["InvalidArgument", "InvalidArgument"], new[] { Show(states, 0), Show(states, 6) });
        Assert.Equal(["the firmware's sleep states: S1 1/2 S2 3/4 S3 5/6 S5 7/7"], _log);
    }

    [Fact]
    public void AStateThatMakesNoSenseIsNotOffered()
    {
        byte[][] bad = [Package(), Package(Int(8), Zero), Package(Zero, Int(8)), Package(Str("x"), Zero), Package(Zero, Str("x")), Package(Int(0x0800)), Int(5)];
        foreach (var value in bad)
        {
            _log.Clear();
            Assert.Equal("NotFound", Show(Read(Named("_S3", value)), 3));
            Assert.Equal([@"\_S3 makes no sense", "the firmware offers no sleep states"], _log);
        }

        _log.Clear();
        Assert.Equal("NotFound", Show(Read(Method("_S3", 0, Return(N("NONE")))), 3));
        Assert.StartsWith(@"\_S3 failed: ", _log[0]);
    }

    [Fact]
    public void OnlyPowerOffIsSearchedForWhenTheCodeDoesNotWork()
    {
        // Both are there, but under a condition that does not hold.
        var states = Read(If(Zero, Named(@"\_S3", Package(One, One)), Named(@"\_S5", Package(Int(2), Int(3)))));
        Assert.Equal(("NotFound", "2/3"), (Show(states, 3), Show(states, 5)));
        Assert.Equal(["the firmware's sleep states: S5 2/3 (found without running its code)"], _log);
    }

    // ---- The methods --------------------------------------------------------------------------------------------------

    private static byte[] Tell(string path, string name) => Method(path, 1, Store(Str(name), Debug), Store(Arg(0), Debug));

    private string Output()
    {
        var output = string.Join(" ", _host.Output);
        _host.Output.Clear();
        return output;
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(5, 0)]
    public void TheMethodsRunInOrderWithTheirArguments(byte state, int indicator)
    {
        var all = Enumerable.Range(1, 5).Select(number => Named("_S" + number, Package(One, One)));
        var states = Read([.. all, Tell("_PTS", "PTS"), Tell("_WAK", "WAK"), Scope(@"\_SI", Tell("_SST", "SST"))]);
        Output();
        Assert.Equal(Status.Ok, states.Prepare(state));
        Assert.Equal($"PTS {state} SST {indicator}", Plain(Output()));
        Assert.Equal(Status.Ok, states.Woke(state));
        Assert.Equal($"SST 2 WAK {state} SST 1", Plain(Output()));
    }

    // The debug object's own way to write numbers and text.
    private static string Plain(string output) => string.Join(" ", output.Split(' ').Select(word => word.Trim('"')).Select(word =>
        word.StartsWith("0x", StringComparison.Ordinal) ? Convert.ToUInt64(word, 16).ToString() : word));

    [Fact]
    public void TheMethodsAreOptionalAndAFailureIsReported()
    {
        var states = Read(Named("_S3", Package(One, One)));
        Assert.Equal((Status.Ok, Status.Ok), (states.Prepare(3), states.Woke(3)));
        Assert.Equal((Status.NotFound, Status.InvalidArgument), (states.Prepare(4), states.Woke(9)));
        _log.Clear();
        states = Read(Named("_S3", Package(One, One)), Method("_PTS", 1, Return(N("NONE"))), Method("_WAK", 0));
        _log.Clear();
        Assert.Equal((Status.WrongType, Status.WrongType), (states.Prepare(3), states.Woke(3)));
        Assert.Equal([@"\_PTS", @"\_WAK"], _log.Select(line => line.Split(' ')[0]));
    }

    // ---- The search ---------------------------------------------------------------------------------------------------

    private static string Search(params byte[][] body) => PowerOffSearch.TryFind(Dsdt(body), out var type) ? $"{type.A}/{type.B}" : "none";

    [Fact]
    public void ThePowerOffValuesAreFoundInTheBytes()
    {
        Assert.Equal("0/1", Search(Device("DEV0"), Named("_S5", Package(Zero, One, Zero, Zero))));
        Assert.Equal("7/5", Search(Named(@"\_S5", Package([0x0A, 7], [0x0B, 5, 0], Zero, Zero))));
        Assert.Equal("3/4", Search(Named("_S5", Package([0x0C, 3, 0, 0, 0], [0x0E, 4, 0, 0, 0, 0, 0, 0, 0]))));
        Assert.Equal("2/1", Search(Named("_S5", Package(Int(0x0102)))));
        // A length of two bytes.
        Assert.Equal("5/5", Search(Named("_S5", Package(Int(5), Int(5), Bytes(new byte[100])))));
        // The first is no value, so the search goes on.
        Assert.Equal("6/6", Search(Named("_S5", Package(N("VAL0"), Zero)), Named("_S5", Package(Int(6), Int(6)))));
        foreach (var none in new[] { Named("_S4", Package(One, One)), Named("_S5", Int(5)), Named("_S5", Package()), Named("_S5", Package(Int(8), Zero)), Str("_S5_") })
            Assert.Equal("none", Search(none));
    }

    /// <summary>Whatever the bytes are, the search stays inside them.</summary>
    [Fact]
    public void CutAndRandomTablesAreSearchedSafely()
    {
        var whole = Dsdt(Named("_S5", Package([0x0C, 3, 0, 0, 0], [0x0E, 4, 0, 0, 0, 0, 0, 0, 0])));
        for (var length = 0; length < whole.Length; length++)
            Assert.False(PowerOffSearch.TryFind(whole[..length], out _));
        var random = new Random(68);
        for (var i = 0; i < 20_000; i++)
        {
            var changed = (byte[])whole.Clone();
            changed[random.Next(36, changed.Length)] = (byte)random.Next(256);
            PowerOffSearch.TryFind(changed[..random.Next(36, changed.Length + 1)], out _);
        }
    }
}
