using DotKernel.Abi;
using DotKernel.Ipc;

namespace DkSubsystem
{
    /// <summary>
    /// What the subsystem serves: a counter for each client. Clients call it through the generated CounterProxy. Change the
    /// protocol number to one of your own.
    /// </summary>
    [IpcInterface(Protocol = 0x0102)]
    public interface ICounter
    {
        /// <summary>Adds to the caller's own counter; QuotaExceeded when there are too many clients.</summary>
        [IpcMethod(1)]
        Status Add(uint amount, out ulong total);
    }
}
