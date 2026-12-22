#nullable enable
using DotKernel.Abi;

namespace DotKernel.Drivers
{
    /// <summary>
    /// One interrupt for a driver (#53), whichever controller delivers it: a wired line, an MSI made through the device's
    /// grant, or a host test's stand-in (#61). A driver waits on it from a thread of its own (<see cref="Wait(ulong)"/>),
    /// services the device, then <see cref="Acknowledge"/>s, which unmasks a level-triggered line.
    /// </summary>
    public abstract partial class Irq
    {
        private protected Irq(bool isMsi, ulong address, uint data)
        {
            IsMsi = isMsi;
            MsiAddress = address;
            MsiData = data;
        }

        public bool IsMsi { get; }

        /// <summary>For an MSI: what the device must write, and where (<see cref="PciConfig.EnableMsi"/>).</summary>
        public ulong MsiAddress { get; }

        public uint MsiData { get; }

        /// <summary>
        /// Waits for the interrupt: <see cref="Status.Ok"/> when it came; <see cref="Status.DeviceRemoved"/> once its device is
        /// being removed (#57), which wakes a thread already waiting; anything else means the Irq is gone.
        /// </summary>
        public abstract Status Wait();

        /// <summary>As <see cref="Wait()"/>, for at most <paramref name="milliseconds"/> (at least 1), then <see cref="Status.TimedOut"/>.</summary>
        public abstract Status Wait(ulong milliseconds);

        /// <summary>After servicing the device: unmasks a level-triggered line; nothing for an edge-triggered one or an MSI.</summary>
        public abstract Status Acknowledge();

        /// <summary>Gives the interrupt up: the line is disabled, or the MSI freed.</summary>
        public abstract void Close();

        /// <summary>
        /// Its device is being removed (#57; the SDK calls this before <c>IDriver.RemoveDevice</c>): every wait, now and later,
        /// returns <see cref="Status.DeviceRemoved"/>.
        /// </summary>
        internal abstract void MarkRemoved();
    }
}
