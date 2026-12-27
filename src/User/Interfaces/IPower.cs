using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>How the machine is to stop (#79).</summary>
    public enum PowerRequest : byte
    {
        None = 0,
        TurnOff = 1,
        Restart = 2,
    }

    /// <summary>
    /// The Power subsystem (#79, plan §13): decides when the machine is turned off or restarted, and tells Init, which does it in order.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IPower
    {
        public const ushort Protocol = 0x0019;

        /// <summary>The bits that Init's notification gets, once.</summary>
        public const ulong TurnOffBit = 1;
        public const ulong RestartBit = 2;

        /// <summary>
        /// With <see cref="ServiceRoles.Admin"/>: stops the machine. It returns at once, and everything ends in the seconds after it.
        /// <see cref="Status.AlreadyExists"/> when it is stopping already.
        /// </summary>
        [IpcMethod(1)]
        Status Request(PowerRequest request);
    }
}
