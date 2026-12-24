using DotKernel.Abi;

namespace DotKernel.Drivers
{
    /// <summary>
    /// A driver's lifecycle (#51, plan §8): one running instance serves every device it matches. <see cref="Start"/> runs
    /// once, then <see cref="AddDevice"/> and <see cref="RemoveDevice"/> for each device as it comes and goes, and
    /// <see cref="Stop"/> before the instance ends. Run it with <see cref="DriverHost.Run"/>.
    /// </summary>
    public interface IDriver
    {
        Status Start();

        /// <summary>A device with all its resources (<see cref="DeviceContext"/>); publish its endpoint once it works.</summary>
        Status AddDevice(DeviceContext device);

        /// <summary>
        /// The device is going (#57): fail its outstanding requests and end its sessions; its capabilities go next. With
        /// <paramref name="surprise"/> it has already gone: do not touch it (its registers read all-ones). Threads waiting on
        /// its interrupts have already woken with <see cref="DotKernel.Abi.Status.DeviceRemoved"/>, and the endpoints it
        /// published are already shut with that status. Close those endpoints rather than revoking them: revoking would take
        /// the clients' sessions away, and they would see an invalid handle instead of the reason.
        /// </summary>
        Status RemoveDevice(DeviceContext device, bool surprise);

        Status Stop();

        Status Suspend();
    }

    /// <summary>A driver that also takes the firmware's notifications for its devices (#66).</summary>
    public interface INotifiedDriver
    {
        /// <summary>The value's meaning is the device's own from 0x80 on, such as 0x80 for a button's press (ACPI 6.x, "Device Object Notifications").</summary>
        Status Notify(DeviceContext device, uint value);
    }

    /// <summary>The driver of a PCI host bridge (#66), or of a controller (#72), whose cards or disks can come and go.</summary>
    public interface ISlotDriver
    {
        /// <summary>
        /// Report what came in the slot and remove what went. <see cref="DotKernel.Abi.Status.WouldBlock"/> to be asked again once
        /// the removals are done.
        /// </summary>
        Status CheckSlot(DeviceContext bridge, uint bus, uint slot);

        /// <summary>Remove everything in the slot, which is still there.</summary>
        Status EjectSlot(DeviceContext bridge, uint bus, uint slot);

        /// <summary>
        /// The ejection has ended (#72): with <paramref name="isEmpty"/> nobody uses what is in the slot, and it can lose its power;
        /// otherwise everything stays as it was.
        /// </summary>
        Status EjectEnded(DeviceContext bridge, uint bus, uint slot, bool isEmpty);
    }
}
