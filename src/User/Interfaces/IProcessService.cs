using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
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

        /// <summary>Device's badge: it starts drivers, whose signatures it checked itself.</summary>
        public const ulong DeviceBadge = 4;

        /// <summary>
        /// The Debug subsystem's badge (#61): it may start nothing, and see and open running apps only in developer mode.
        /// Subsystems and drivers are never among them. Init's <see cref="EndAllOf"/> with it ends the apps it has open,
        /// which a debugger that died would leave stopped for ever.
        /// </summary>
        public const ulong DebugBadge = 5;

        /// <summary>The shell's badge (#215): it may see what the programs use, and nothing else.</summary>
        public const ulong ViewerBadge = 6;

        /// <summary>The <see cref="Use"/> of this is what Process has left for programs that are not started yet.</summary>
        public const ulong Pool = 0;

        /// <summary>
        /// What a program for which nothing is set aside leaves free: room for the lock's hash (LockHash, 32 MiB) and for a service that starts
        /// again. Else an app could take all there is, and the screen could not be unlocked.
        /// </summary>
        public const ulong Headroom = 48UL * 1024 * 1024;

        /// <summary>Init only: the archive of programs, moved to Process. Once only.</summary>
        [IpcMethod(1)]
        Status UsePrograms(MemoryObject programs);

        /// <summary>
        /// Prepares a start of <paramref name="name"/> with <paramref name="arguments"/> and a quota out of Process's own (each 0 part: the
        /// loader's default). It may use up to <paramref name="memoryBytes"/>; <paramref name="guaranteedBytes"/> are set aside for it, which only
        /// Init and Device may ask for (#257). A program without any leaves <see cref="Headroom"/> free. With a <paramref name="requiredSubsystem"/>, the program's ELF note must name
        /// it. <see cref="Status.NotFound"/> when the archive has no such program.
        /// </summary>
        [IpcMethod(2)]
        Status Prepare(string name, string arguments, ulong memoryBytes, ulong guaranteedBytes, ulong threads, ulong capabilities, ulong cpuWeight,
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
        /// a supervisor that died (Device's drivers, ApiNative's apps), and says how many. Nobody can ask how those ended any more.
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
        /// How <paramref name="process"/> ended (#60), for a supervisor's crash report: exited, killed, or the fault with its place in the program (#206), and
        /// not where the program was. Read before <see cref="ExitStatus"/>, which forgets the process.
        /// </summary>
        [IpcMethod(9)]
        Status ExitRecord(ulong process, out string fault);

        /// <summary>
        /// Init only, once (#60): Process's Log writer, with the audit flag, for app signature refusals. Process starts before
        /// Log, so it gets it by IPC rather than at start. <paramref name="reader"/> is for <see cref="DebugLog"/>.
        /// </summary>
        [IpcMethod(10)]
        Status UseLog(Endpoint writer, Endpoint reader);

        /// <summary>Init only, once (#61): Console with the prompt role, to ask the owner for developer mode with.</summary>
        [IpcMethod(11)]
        Status UsePrompt(Endpoint console);

        /// <summary>
        /// Debug only (#61): turns developer mode on, once the owner has said yes at the trusted prompt.
        /// <see cref="Status.WouldBlock"/> while the prompt is up, <see cref="Status.MissingRights"/> once refused or
        /// unanswered. Asked once: either answer stands until the machine restarts.
        /// </summary>
        [IpcMethod(12)]
        Status EnableDebugging();

        /// <summary>Debug only, in developer mode (#61): the <paramref name="index"/>th running app; <see cref="Status.NotFound"/> past the last.</summary>
        [IpcMethod(13)]
        Status DebugApp(uint index, out ulong process, out string name);

        /// <summary>
        /// Debug only, in developer mode (#61): a capability to running app <paramref name="process"/>, with Manage. One at a time each.
        /// <paramref name="loadAddress"/> is what the loader added to the addresses in its program file (#189). <paramref name="heldAt"/> is 0, or, for one that
        /// <see cref="DebugStart"/> was for, where its first instruction is, before which its one thread is suspended.
        /// </summary>
        [IpcMethod(14)]
        Status DebugOpen(ulong process, out Capability handle, out ulong loadAddress, out ulong heldAt);

        /// <summary>Debug only (#61): it has let the app go, so a loss of Debug no longer ends it.</summary>
        [IpcMethod(15)]
        Status DebugClose(ulong process);

        /// <summary>
        /// ApiNative (#78) and Device (#80): as <see cref="Prepare"/>, but from <paramref name="program"/>, moved to Process: an archive as
        /// <see cref="UsePrograms"/> takes it. An app has its manifest and its signature beside it, which Process verifies in a copy of its own.
        /// </summary>
        [IpcMethod(16)]
        Status PrepareInstalled(MemoryObject program, string name, string arguments, ulong memoryBytes, ulong guaranteedBytes, ulong threads, ulong capabilities, ulong cpuWeight,
            string requiredSubsystem, out ulong spawn);

        /// <summary><see cref="ViewerBadge"/> only (#215): the running program at <paramref name="index"/>, whoever started it; <see cref="Status.NotFound"/> past the last.</summary>
        [IpcMethod(17)]
        Status Running(uint index, out ulong process, out string name);

        /// <summary>
        /// <see cref="ViewerBadge"/> only (#215): one part of a program's quota, what it uses of that and the most that it used; or of the
        /// <see cref="Pool"/>. A CPU weight is a share and not used up: all three are the weight.
        /// </summary>
        [IpcMethod(18)]
        Status Use(ulong process, QuotaPart part, out ulong limit, out ulong used, out ulong peak);

        /// <summary>Init only (#257): a copy of the archive of programs, for Storage. Init keeps no more of it than it needs itself.</summary>
        [IpcMethod(19)]
        Status CopyPrograms(out MemoryObject programs);

        /// <summary>
        /// ApiNative only (#204): the prepared start <paramref name="spawn"/> is for the debugger. It stays before its first instruction until Debug has opened it
        /// and lets it go, and a loss of Debug ends it. <see cref="Status.MissingRights"/> outside developer mode, whatever Debug told ApiNative.
        /// </summary>
        [IpcMethod(20)]
        Status DebugStart(ulong spawn);

        /// <summary>Debug only (#207): the system's log, for reading only. <see cref="Status.MissingRights"/> outside developer mode, which the owner was told includes this.</summary>
        [IpcMethod(21)]
        Status DebugLog(out Endpoint reader);
    }

    /// <summary>What a quota is made of (#38).</summary>
    public enum QuotaPart : uint
    {
        /// <summary>In bytes.</summary>
        Memory = 0,
        Threads = 1,
        Capabilities = 2,
        CpuWeight = 3,

        /// <summary>In bytes: what is set aside for its own use (#257), which is its limit, and how much of that it uses.</summary>
        GuaranteedMemory = 4,
    }
}
