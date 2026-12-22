using DotKernel.Abi;
using DotKernel.Ipc;

namespace DkDriver
{
    /// <summary>
    /// What the driver publishes for each device. A client opens a session through the Device subsystem and calls it through
    /// the generated FactorialProxy. Change the protocol number to one of your own.
    /// </summary>
    [IpcInterface(Protocol = 0x0101)]
    public interface IFactorial
    {
        /// <summary><paramref name="n"/>'s factorial, computed by the device: at most 12, the last that fits 32 bits.</summary>
        [IpcMethod(1)]
        Status Compute(uint n, out uint result);
    }
}
