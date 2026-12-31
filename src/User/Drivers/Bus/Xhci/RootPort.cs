#nullable enable
namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>One of the controller's own ports (#81), and the device on it.</summary>
    internal sealed class RootPort
    {
        public RootPort(int number, bool isUsb3, uint slotType)
        {
            Number = number;
            IsUsb3 = isUsb3;
            SlotType = slotType;
        }

        /// <summary>From 1.</summary>
        public int Number { get; }

        public bool IsUsb3 { get; }

        /// <summary>What a slot for a device on it is asked for with (§7.2.2.1.4).</summary>
        public uint SlotType { get; }

        /// <summary>Something happened there that nobody has looked at.</summary>
        public bool IsChanged { get; set; }

        /// <summary>How often in a row the device on it could not be brought up.</summary>
        public int Failures { get; set; }

        /// <summary>The controller was reset since the last failure: a device that shows up now is the one that failed.</summary>
        public bool IsAsBefore { get; set; }

        /// <summary>It is to be looked at again once a hub's driver has given back the reservation of the address.</summary>
        public bool IsPostponed { get; set; }

        /// <summary>The device on it did not wake (#234), and is given up and brought up anew.</summary>
        public bool NeedsReset { get; set; }

        /// <summary>What is on it and has a slot.</summary>
        public UsbDevice? Device { get; set; }
    }
}
