#nullable enable
namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>The memory of one of the controller's device slots (#81). It is kept for the next device that gets the slot.</summary>
    internal sealed class UsbDevice
    {
        /// <summary>A slot and 31 endpoints, of 64 bytes at most.</summary>
        public const int ContextBytes = 32 * 64;

        public UsbDevice(uint slot, DmaBuffer context, DmaBuffer control)
        {
            Slot = slot;
            Context = context;
            Control = new ProducerRing(control);
        }

        public uint Slot { get; }

        /// <summary>The controller's own, while the slot is enabled.</summary>
        public DmaBuffer Context { get; }

        /// <summary>The default endpoint's transfers.</summary>
        public ProducerRing Control { get; }
    }
}
