#nullable enable
using DotOS.Drivers.Usb.Host;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>A pipe with its ring (#82).</summary>
    internal sealed class XhciPipe : UsbPipe
    {
        public XhciPipe(uint slot, UsbEndpoint? endpoint, ProducerRing ring)
            : base(slot, endpoint)
        {
            Ring = ring;
        }

        public ProducerRing Ring { get; }
    }
}
