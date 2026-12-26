using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Log subsystem (#60, plan §14.3): structured events from every component, the newest in memory and all on the system volume (#78), each recorded under the name
    /// its supervisor minted for it; a hash-chained audit stream; crash reports; and the kernel's own log.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface ILog
    {
        public const ushort Protocol = 0x000B;

        /// <summary>Writer: an event in the caller's own stream.</summary>
        [IpcMethod(1)]
        Status Write(LogLevel level, string message);

        /// <summary>
        /// Delegator: a writer for <paramref name="name"/>, which must start with the caller's prefix (<c>system.</c>,
        /// <c>app.</c> or <c>driver.</c>); only Init may add <paramref name="flags"/> (<see cref="LogBadges.Flags"/>).
        /// </summary>
        [IpcMethod(2)]
        Status Mint(string name, ulong flags, out Endpoint writer);

        /// <summary>Auditor: an event in the audit stream, chained to the one before.</summary>
        [IpcMethod(3)]
        Status Audit(string message);

        /// <summary>Reporter: a crash report for <paramref name="component"/>, with the fault and that stream's last lines.</summary>
        [IpcMethod(4)]
        Status CrashReport(string component, string fault);

        /// <summary>
        /// Reader: the event numbered <paramref name="index"/>, or the oldest kept if it was dropped (<paramref name="number"/>
        /// says which); <see cref="Status.NotFound"/> past the newest.
        /// </summary>
        [IpcMethod(5)]
        Status Read(ulong index, out ulong number, out string stream, out LogLevel level, out ulong time, out string message);

        /// <summary>Reader: checks the audit chain from its start; <paramref name="count"/> is how many events it holds.</summary>
        [IpcMethod(6)]
        Status VerifyAudit(out ulong count);

        /// <summary>
        /// Init (the system delegator, #78): signals bit 1 of <paramref name="done"/> when all that was logged is on disk, or cannot be
        /// brought there. Nothing after that is written: the system is about to stop.
        /// </summary>
        [IpcMethod(7)]
        Status Finish(Notification done);
    }
}
