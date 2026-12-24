using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;
using DotKernel.AcpiSubsystem.Events;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;
using static DotKernel.Tests.Host.Infrastructure.Asl;

namespace DotKernel.Tests.Host;

/// <summary>Which method each interrupt of a Generic Event Device calls for (#69).</summary>
public sealed class EventDeviceTests
{
    private readonly AmlTestHost _host = new();

    private static Interrupt Line(uint number, bool isLevel) => new(number, isLevel, false, false, isIsa: false);

    private static byte[] Says(string method, int arguments = 0) =>
        Method(method, arguments, [.. new[] { Store(Str(method), Debug) }, .. arguments == 0 ? Array.Empty<byte[]>() : [Store(Arg(0), Debug)]]);

    private (AmlInterpreter, AmlNode) Load(params byte[][] methods)
    {
        var interpreter = new AmlInterpreter(_host);
        Assert.Equal(AmlError.None, interpreter.Load(Dsdt(Device("GED0", methods))).Error);
        return (interpreter, interpreter.Find("GED0")!);
    }

    [Fact]
    public void ALineHasItsOwnMethodOrTheCommonOne()
    {
        var (interpreter, node) = Load(Says("_E29"), Says("_L2A"), Says("_EVT", 1));
        // The third is an edge, whose own method would be _E2A; the last two have no such names at all.
        var events = EventDevice.Read(node, [Line(0x29, false), Line(0x2A, true), Line(0x2A, false), Line(0x129, false), Line(uint.MaxValue, true)])!;
        for (var i = 0; i < 5; i++)
        {
            Assert.True(events.TryRun(interpreter, i, out var result));
            Assert.Equal(AmlError.None, result.Error);
        }

        Assert.Equal(["_E29", "_L2A", "_EVT", "0x000000000000002A", "_EVT", "0x0000000000000129", "_EVT", "0x00000000FFFFFFFF"], _host.Output.Select(line => line.Trim('"')));
        Assert.False(events.TryRun(interpreter, 5, out _));
        Assert.False(events.TryRun(interpreter, byte.MaxValue, out _));
    }

    [Fact]
    public void ALineWithoutAMethodIsNotHandled()
    {
        var (interpreter, node) = Load(Says("_E29"));
        Assert.Null(EventDevice.Read(node, [Line(0x2A, false)]));
        Assert.Null(EventDevice.Read(node, []));
        var events = EventDevice.Read(node, [Line(0x2A, false), Line(0x29, false)])!;
        Assert.False(events.TryRun(interpreter, 0, out _));
        Assert.True(events.TryRun(interpreter, 1, out _));
    }

    [Fact]
    public void AMethodThatFailsSaysSo()
    {
        var (interpreter, node) = Load(Method("_EVT", 1, Store(N("NONE"), Debug)));
        Assert.True(EventDevice.Read(node, [Line(1, false)])!.TryRun(interpreter, 0, out var result));
        Assert.NotEqual(AmlError.None, result.Error);
    }
}
