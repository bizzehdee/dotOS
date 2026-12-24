#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>
    /// A device whose state the firmware's code gives (#67). <see cref="Refresh"/> asks the firmware, on the driver's own thread, and
    /// keeps one unchanging reading, which clients get at once: none of them waits for the firmware. Tested on the host.
    /// </summary>
    internal abstract class WatchedDevice
    {
        protected const ulong Second = 1_000_000_000;

        /// <summary>Nothing to look at until the firmware notifies.</summary>
        public const ulong Never = ulong.MaxValue;

        protected WatchedDevice(ulong id) => Id = id;

        public ulong Id { get; }

        /// <summary>What serves the device's interface.</summary>
        public abstract IIpcDispatcher Dispatcher { get; }

        /// <summary>Reads the device; in how many nanoseconds to do it again.</summary>
        public abstract ulong Refresh();

        /// <summary>The firmware notified <paramref name="value"/>; a <see cref="Refresh"/> follows.</summary>
        public virtual void Notified(uint value)
        {
        }

        /// <summary>The ACPI subsystem starts, or was restarted during the call: what was read last still counts, and it is asked again soon.</summary>
        protected static bool IsAway(Status status) => status is Status.WouldBlock or Status.PeerDied;

        protected static ulong ReadOr(IAcpiDevice firmware, AcpiValue what, byte index, ulong otherwise, ref bool isAway)
        {
            var status = firmware.Read(what, index, out var value);
            isAway |= IsAway(status);
            return status == Status.Ok ? value : otherwise;
        }
    }
}
