using DotOS.Sdk.Testing;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>A USB host controller of any kind (#132), with <see cref="SimulatedUsbDevice"/>s on it.</summary>
internal abstract class SimulatedController(int length) : HostRegisterBlock(length)
{
    public HostIrq Interrupt { get; } = new();

    /// <summary>What the driver did that the controller, or USB, does not allow.</summary>
    public List<string> Mistakes { get; } = [];

    /// <summary>A device may have something to say now.</summary>
    public abstract void Stir();
}
