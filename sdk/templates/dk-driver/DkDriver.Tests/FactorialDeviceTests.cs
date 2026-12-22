using DotKernel.Abi;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DkDriver.Tests;

/// <summary>The driver's logic against a simulated device, called through the generated proxy as a client would.</summary>
public sealed class FactorialDeviceTests
{
    [Fact]
    public void ComputesThroughTheGeneratedProxy()
    {
        var device = Open(new SimulatedDevice());
        var endpoint = HostIpc.Serve(new FactorialDispatcher(device));
        var client = new FactorialProxy(endpoint);
        Assert.Equal(Status.Ok, client.Compute(5, out var result));
        Assert.Equal(120u, result);
        Assert.Equal(Status.InvalidArgument, client.Compute(13, out _));
        device.Retire();
        Assert.Equal(Status.DeviceRemoved, client.Compute(5, out _));
        HostIpc.Stop(endpoint);
    }

    [Fact]
    public void RefusesAnotherDeviceAndGivesUpOnOneThatHangsOrGoes()
    {
        Assert.Equal(Status.InvalidArgument, FactorialDevice.Open(new HostRegisterBlock(0x100), out _));
        Assert.Equal(Status.TimedOut, Open(new SimulatedDevice { Hangs = true }).Compute(5, out _));
        var registers = new SimulatedDevice();
        var device = Open(registers);
        registers.Gone = true;
        Assert.Equal(Status.DeviceRemoved, device.Compute(5, out _));
    }

    private static FactorialDevice Open(HostRegisterBlock registers)
    {
        Assert.Equal(Status.Ok, FactorialDevice.Open(registers, out var device));
        return device;
    }

    /// <summary>The device's side: it computes as soon as a number is written, unless it hangs.</summary>
    private sealed class SimulatedDevice : HostRegisterBlock
    {
        public SimulatedDevice() : base(0x100) => Bytes[0] = 0xED;

        public bool Hangs { get; init; }

        protected override void Written(int offset, int width)
        {
            if (offset != 0x08)
                return;
            Bytes[0x20] = Hangs ? (byte)1 : (byte)0;
            var result = 1u;
            for (var i = BitConverter.ToUInt32(Bytes.Slice(0x08, 4)); i > 1; i--)
                result *= i;
            BitConverter.TryWriteBytes(Bytes.Slice(0x08, 4), result);
        }
    }
}
