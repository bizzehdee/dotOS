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

        /// <summary>The device is going: fail its outstanding requests and end its sessions; its capabilities go next.</summary>
        Status RemoveDevice(DeviceContext device);

        Status Stop();

        Status Suspend();
    }
}
