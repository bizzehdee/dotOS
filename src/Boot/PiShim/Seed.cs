using DotKernel.Hal.DeviceTree;

namespace DotOS.Boot.PiShim
{
    /// <summary>The random number that says where the kernel goes (#105): the firmware's, or else one from the chip's generator.</summary>
    internal static unsafe class Seed
    {
        // As Linux's bcm2835-rng driver has them: Broadcom describes this device nowhere in public.
        private const ulong Control = 0x00;
        private const ulong Status = 0x04;
        private const ulong Data = 0x08;
        private const uint ControlOn = 1;
        private const uint StatusWarmUp = 0x4_0000;
        private const int StatusWordsShift = 24;
        private const ulong WaitMicroseconds = 100_000;

        public static bool TryTake(FlattenedDeviceTree tree, out ulong value)
        {
            value = 0;
            if (tree.TryFindTopLevelNode("chosen", out var chosen) && tree.TryGetProperty(chosen, "kaslr-seed", out var bytes, out var length))
            {
                // Programs can read the device tree, and must not learn where the kernel is.
                for (uint i = 0; i < length; i++)
                {
                    value = (value << 8) ^ (value >> 56) ^ bytes[i];
                    bytes[i] = 0;
                }

                if (value != 0)
                    return true;
            }

            if (!tree.TryFindRegisters("brcm,bcm2835-rng", 0, out _, out var registers, out _))
                return false;
            Machine.Write32(registers + Status, StatusWarmUp);
            Machine.Write32(registers + Control, ControlOn);
            var deadline = Machine.Deadline(WaitMicroseconds);
            for (var word = 0; word < 2; word++)
            {
                while (Machine.Read32(registers + Status) >> StatusWordsShift == 0)
                {
                    if (Machine.IsPast(deadline))
                        return false;
                }

                value = (value << 32) | Machine.Read32(registers + Data);
            }

            return value != 0;
        }
    }
}
