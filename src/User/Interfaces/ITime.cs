using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Time subsystem (#56, plan §2): monotonic time from the kernel clock, and wall-clock UTC once a clock source (an
    /// RTC driver, later SNTP) has set it. No time zones yet (M11, M13).
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface ITime
    {
        public const ushort Protocol = 0x0005;

        /// <summary>Nanoseconds since boot.</summary>
        [IpcMethod(1)]
        Status Monotonic(out ulong nanoseconds);

        /// <summary>Nanoseconds since 1970-01-01T00:00:00Z; <see cref="Status.WouldBlock"/> until a source has set it.</summary>
        [IpcMethod(2)]
        Status UtcNow(out ulong unixNanoseconds);

        /// <summary>Source only (<see cref="ServiceRoles.Source"/>): UTC is <paramref name="unixNanoseconds"/> now.</summary>
        [IpcMethod(3)]
        Status SetUtc(ulong unixNanoseconds);
    }
}
