namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>What a port says of a device's speed (xHCI 1.2c §7.2.2.1.1). Higher values are faster kinds of <see cref="Super"/>.</summary>
    internal enum UsbSpeed : uint
    {
        Full = 1,
        Low = 2,
        High = 3,
        Super = 4,
    }
}
