using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>What powers the machine from outside (#67).</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IAcAdapter
    {
        public const ushort Protocol = 0x0012;

        /// <summary><see cref="Status.WouldBlock"/> until it is known.</summary>
        [IpcMethod(1)]
        Status Read(out bool isOnline);
    }
}
