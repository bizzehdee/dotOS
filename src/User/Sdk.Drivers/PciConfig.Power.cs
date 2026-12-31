using System.Threading;
using DotOS.User.Runtime;

namespace DotOS.Drivers
{
    /// <summary>A function's own power (#109): D0, in which it works, and D3, in which only its configuration space answers.</summary>
    public sealed partial class PciConfig
    {
        private const byte CapabilityPower = 0x01;
        private const ulong PowerControl = 4;               // PCI Express base specification 5.0, §7.5.2.2
        private const ushort PowerState = 3;
        private const ushort KeepsState = 1 << 3;           // "No Soft Reset"
        private const ushort PowerEvent = 1 << 15;          // where a one clears
        private const int TurnOnMilliseconds = 10;        // §5.9

        /// <summary>
        /// Whether <see cref="TurnOff"/> does anything. Only for a function that has its configuration still when it is on again: without that, a driver that takes over from one
        /// that ended in between would find nothing of what the bus gave it.
        /// </summary>
        public bool CanTurnOff => FindCapability(CapabilityPower) is not 0 and var power && (Space.Read16(power + PowerControl) & KeepsState) != 0;

        /// <summary>It does nothing any more, and its registers do not answer, until <see cref="TurnOn"/>. Nothing may be under way.</summary>
        public void TurnOff()
        {
            if (CanTurnOff)
                SetPower(PowerState);
        }

        /// <summary>Returns once it can be used. What the device itself kept is its driver's to know.</summary>
        public void TurnOn()
        {
            var power = FindCapability(CapabilityPower);
            if (power == 0 || (Space.Read16(power + PowerControl) & PowerState) == 0)
                return;
            SetPower(0);
            Thread.Sleep(TurnOnMilliseconds);
        }

        private void SetPower(ushort state)
        {
            var at = FindCapability(CapabilityPower) + PowerControl;
            Space.Write16(at, (ushort)(Space.Read16(at) & ~(PowerState | PowerEvent) | state));
        }
    }
}
