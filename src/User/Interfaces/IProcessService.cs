using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Process subsystem (#56, plan §2): the one place programs are started, from the archive Init hands it. A caller
    /// prepares a start, grants it capabilities, runs it, and later reads how it ended; each caller (by its badge) sees only
    /// the processes it started. Init calls with <see cref="InitBadge"/>; it gives other subsystems (ApiNative, Device)
    /// badged capabilities of their own. Apps never get one.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IProcessService
    {
        public const ushort Protocol = 0x0003;

        /// <summary>Init's badge; only Init may hand over the programs.</summary>
        public const ulong InitBadge = 1;

        /// <summary>
        /// ApiNative's badge (#59): every program it starts is an app, whose signature, covering its ELF and its manifest,
        /// Process verifies with the build key before the start.
        /// </summary>
        public const ulong ApiNativeBadge = 2;

        /// <summary>Init only: the archive of programs, moved to Process. Once only.</summary>
        [IpcMethod(1)]
        Status UsePrograms(MemoryObject programs);

        /// <summary>
        /// Prepares a start of <paramref name="name"/> with <paramref name="arguments"/> and a quota carved from Process's own
        /// (each 0 part: the loader's default). With a <paramref name="requiredSubsystem"/>, the program's ELF note must name
        /// it. <see cref="Status.NotFound"/> when the archive has no such program.
        /// </summary>
        [IpcMethod(2)]
        Status Prepare(string name, string arguments, ulong memoryBytes, ulong threads, ulong capabilities, ulong cpuWeight,
            string requiredSubsystem, out ulong spawn);

        /// <summary>Gives the prepared program <paramref name="capability"/> as its next initial handle, with at most <paramref name="rights"/>.</summary>
        [IpcMethod(3)]
        Status Grant(ulong spawn, Capability capability, Rights rights);

        /// <summary>Starts the prepared program; bit 1 of <paramref name="ended"/> is signalled when it ends.</summary>
        [IpcMethod(4)]
        Status Run(ulong spawn, Notification ended, out ulong process);

        /// <summary>How <paramref name="process"/> ended, after which it is forgotten; <see cref="Status.WouldBlock"/> while it runs.</summary>
        [IpcMethod(5)]
        Status ExitStatus(ulong process, out ulong code);

        /// <summary>Ends <paramref name="process"/> as a fault would (its exit code is then the killed code), or discards a start that was prepared but not run.</summary>
        [IpcMethod(6)]
        Status Kill(ulong process);

        /// <summary>
        /// Init only (#58): ends every program started by the caller with badge <paramref name="owner"/>, as before restarting
        /// a supervisor that died (Device's drivers, ApiNative's apps), and says how many.
        /// </summary>
        [IpcMethod(7)]
        Status EndAllOf(ulong owner, out uint ended);

        /// <summary>
        /// The manifest beside program <paramref name="name"/> in the archive, <c>&lt;name&gt;.manifest</c> (#58), as text;
        /// <see cref="Status.NotFound"/> without one.
        /// </summary>
        [IpcMethod(8)]
        Status Manifest(string name, out string text);

        /// <summary>
        /// How <paramref name="process"/> ended (#60), for a supervisor's crash report: <paramref name="end"/> 1 exited, 2 a fault
        /// killed it, 3 killed; for a fault, the trap's name, pc and the address it touched (0 when none). Read before
        /// <see cref="ExitStatus"/>, which forgets the process.
        /// </summary>
        [IpcMethod(9)]
        Status ExitRecord(ulong process, out byte end, out string trap, out ulong pc, out ulong address);

        /// <summary>
        /// Init only, once (#60): Process's Log writer, with the audit flag, for app signature refusals. Process starts before
        /// Log, so it gets it by IPC rather than at start.
        /// </summary>
        [IpcMethod(10)]
        Status UseLog(Endpoint writer);
    }
}
