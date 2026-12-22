using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Tests.Shared
{
    /// <summary>
    /// The test interface edu-driver publishes for each edu device it drives through Device (#51), and device-tests calls
    /// through a session. Linked into both programs.
    /// </summary>
    [IpcInterface(Protocol = 0x7E5A)]
    public interface IEduDevice
    {
        /// <summary>edu's factorial unit, through the driver's mapped registers.</summary>
        [IpcMethod(1)]
        Status Factorial(uint n, out uint result);

        /// <summary>The caller's session badge, as the driver sees it.</summary>
        [IpcMethod(2)]
        Status Session(out ulong badge);

        /// <summary>Ends the driver with an unhandled failure, as a driver bug would.</summary>
        [IpcMethod(3)]
        Status Crash();

        /// <summary>
        /// Closes the driver's own capability to its control endpoint (#141). Nobody else may hold one that can receive, so the
        /// endpoint closes and the driver ends.
        /// </summary>
        [IpcMethod(4)]
        Status CloseControl();

        /// <summary>
        /// Has the driver refuse this device the next time it is given it, even by another instance (#153): the mark is kept in
        /// the device.
        /// </summary>
        [IpcMethod(5)]
        Status RefuseNext();
    }
}
