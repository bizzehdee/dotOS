using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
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

        /// <summary>There is a new power profile (#102), which <see cref="GetProfile"/> tells. A bit alone, as two changes in a row would mix.</summary>
        public const ulong ProfileBit = 8;

        /// <summary>
        /// With <see cref="ServiceRoles.Admin"/>: stops the machine. It returns at once, and everything ends in the seconds after it.
        /// <see cref="Status.AlreadyExists"/> when it is stopping already.
        /// </summary>
        [IpcMethod(1)]
        Status Request(PowerRequest request);

        /// <summary>The badge of Init's own capability, for <see cref="CpuDone"/>.</summary>
        public const ulong InitBadge = 1;

        /// <summary>
        /// With <see cref="ServiceRoles.Admin"/> (#101): asks about CPU <paramref name="cpu"/>, or for it to stop or start. It returns at once, and
        /// <see cref="CpuAnswer"/> has the answer. <see cref="Status.WouldBlock"/> while another request is under way.
        /// </summary>
        [IpcMethod(2)]
        Status AskCpu(uint cpu, CpuRequest request);

        /// <summary>
        /// With <see cref="ServiceRoles.Admin"/>: what came of the last request, once. <see cref="Status.WouldBlock"/> until Init is done with it,
        /// <see cref="Status.NotFound"/> for a CPU there is not, <see cref="Status.AlreadyExists"/> when it was so already,
        /// <see cref="Status.NotImplemented"/> for one that has to stay on, <see cref="Status.DeviceError"/> when it did not start,
        /// <see cref="Status.TimedOut"/> when nothing was asked, as after Power restarted.
        /// </summary>
        [IpcMethod(3)]
        Status CpuAnswer(out bool isOnline);

        /// <summary>From Init alone: what it did with the request that <see cref="CpuRequestBits"/> brought it.</summary>
        [IpcMethod(4)]
        Status CpuDone(Status result, bool isOnline);

        /// <summary>With <see cref="ServiceRoles.Admin"/> (#102): keeps the profile as a setting, and has the CPUs go by it.</summary>
        [IpcMethod(5)]
        Status SetProfile(PowerProfile profile);

        /// <summary>With <see cref="ServiceRoles.Admin"/>, or from Init: the one that holds.</summary>
        [IpcMethod(6)]
        Status GetProfile(out PowerProfile profile);
    }
}
