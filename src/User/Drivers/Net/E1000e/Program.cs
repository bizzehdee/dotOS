#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Net.E1000e
{
    /// <summary>Intel 82574 gigabit network cards (#87), each published as an <see cref="INetDevice"/>.</summary>
    [Driver("e1000e", Version = "0.1.0")]
    [MatchPci(0x8086, 0x10D3)]
    [MatchPci(0x8086, 0x10F6)]
    [Provides(typeof(INetDevice))]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class E1000eDriver : NetCardDriver
    {
        private const int RegistersBar = 0;

        // The PCI Express capability, and its Link Control with the states that the link may sleep in.
        private const byte CapabilityExpress = 0x10;
        private const ulong LinkControl = 0x10;
        private const ushort SleepStates = 3;

        private static int Main() => DriverHost.Run(new E1000eDriver());

        protected override Status Open(DeviceContext device, Notification signal, out INetCard? card, out Irq? irq)
        {
            card = null;
            irq = null;
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            // Until it is reset it may still have the rings of a driver that was killed, in memory that is somebody else's now (#169).
            config.Disable(PciCommand.BusMaster);
            config.Enable(PciCommand.MemorySpace);
            status = device.MapBar(config, RegistersBar, out var registers);
            if (status != Status.Ok)
                return status;
            // The card loses frames when its link sleeps (specification update, erratum 25).
            var express = config.FindCapability(CapabilityExpress);
            if (express != 0)
                config.Space.Write16(express + LinkControl, (ushort)(config.Space.Read16(express + LinkControl) & ~SleepStates));

            // MSI and not MSI-X: with that the card divides its causes among several vectors.
            config.Enable(PciCommand.InterruptDisable);
            if (device.MessageInterrupt(signal, InterruptBit, out var message) == Status.Ok)
            {
                if (config.EnableMsi(message.MsiAddress, message.MsiData) == Status.Ok)
                    irq = message;
                else
                    message.Close();
            }

            status = E1000eCard.Open(registers, bytes => device.AllocateDma(bytes, out var buffer) == Status.Ok ? buffer : null, irq != null, isOn =>
            {
                if (isOn)
                    config.Enable(PciCommand.BusMaster);
                else
                    config.Disable(PciCommand.BusMaster);
            }, out var opened);
            card = opened;
            return status;
        }
    }
}
