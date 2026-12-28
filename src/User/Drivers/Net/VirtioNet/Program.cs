#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Net.VirtioNet
{
    /// <summary>Virtio network cards (#87), each published as an <see cref="INetDevice"/>.</summary>
    [Driver("virtio-net", Version = "0.1.0")]
    [MatchPci(0x1AF4, 0x1041)]
    [MatchPci(0x1AF4, 0x1000)]
    [Provides(typeof(INetDevice))]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class VirtioNetDriver : NetCardDriver
    {
        // Set by whoever makes an address up, clear in one that is for a single card (IEEE 802).
        private const ulong LocalAddress = 0x02;

        private static int Main() => DriverHost.Run(new VirtioNetDriver());

        protected override Status Open(DeviceContext device, Notification signal, out INetCard? card, out Irq? irq)
        {
            card = null;
            irq = null;
            var status = VirtioPciDevice.Open(device, out var transport);
            if (status != Status.Ok)
                return status;
            if (device.MessageInterrupt(signal, InterruptBit, out var message) == Status.Ok)
            {
                if (transport.UseMsiX(message.MsiAddress, message.MsiData) == Status.Ok)
                    irq = message;
                else
                    message.Close();
            }

            var own = LocalAddress | (Clock.MonotonicNanoseconds & 0xFF_FFFF_FFFF) << 8;
            status = VirtioCard.Open(transport, bytes => device.AllocateDma(bytes, out var buffer) == Status.Ok ? buffer : null,
                irq == null ? VirtioPciDevice.NoVector : (ushort)0, own, out var opened);
            card = opened;
            if (status != Status.Ok)
                transport.Reset();
            return status;
        }
    }
}
