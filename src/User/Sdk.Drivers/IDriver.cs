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
}
