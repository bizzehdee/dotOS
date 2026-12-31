using DotKernel.Hal.DeviceTree;

namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// The card slot's pins, GPIO 48 to 53 ("BCM2835 ARM Peripherals", chapter 6). Two controllers can have them. The firmware's may be the one that the Wi-Fi
    /// needs, and the kernel's driver is for the other (#133). How they are pulled stays as the firmware set it up for the card.
    /// </summary>
    internal static unsafe class CardPins
    {
        private const ulong FunctionSelect4 = 0x10;                 // GPIO 40 to 49, three bits each
        private const ulong FunctionSelect5 = 0x14;                 // GPIO 50 to 53
        private const uint FunctionsOf48And49 = 0x3F << 24;
        private const uint FunctionsOf50To53 = 0xFFF;
        private const uint Alternate0 = 0x924;                      // 4, four times

        public static void Initialise(FlattenedDeviceTree tree)
        {
            if (!tree.TryFindRegisters("brcm,bcm2835-gpio", 0, out _, out var pins, out _))
                return;
            Machine.Write32(pins + FunctionSelect4, (Machine.Read32(pins + FunctionSelect4) & ~FunctionsOf48And49) | (Alternate0 << 24 & FunctionsOf48And49));
            Machine.Write32(pins + FunctionSelect5, (Machine.Read32(pins + FunctionSelect5) & ~FunctionsOf50To53) | Alternate0);
        }
    }
}
