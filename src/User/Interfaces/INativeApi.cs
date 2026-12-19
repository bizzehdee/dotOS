using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Native API subsystem (#49, plan §2 "Application API layers"): it starts apps whose image names the native
    /// subsystem, gives each its own endpoint to it and its own Name identity, and watches them end. Init calls with
    /// <see cref="InitBadge"/>; each app calls with the badge ApiNative gave it, which is also its id.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface INativeApi
    {
        /// <summary>The protocol number on the wire (docs/toolchain.md, "IPC protocols").</summary>
        public const ushort Protocol = 0x0002;

        /// <summary>Init's badge on ApiNative's endpoint; apps' badges start at 2^32.</summary>
        public const ulong InitBadge = 1;

        /// <summary>Init only: the archive of programs to start apps from, moved to ApiNative. Once only.</summary>
        [IpcMethod(1)]
        Status UsePrograms(MemoryObject programs);

        /// <summary>
        /// Init only: starts the program <paramref name="name"/> as an app with <paramref name="arguments"/>; bit 1 of
        /// <paramref name="ended"/> is signalled when it ends. <paramref name="app"/> is its id, for <see cref="AppExitStatus"/>.
        /// </summary>
        [IpcMethod(2)]
        Status StartApp(string name, string arguments, Notification ended, out ulong app);

        /// <summary>Init only: how app <paramref name="app"/> ended, after which it is forgotten; <see cref="Status.WouldBlock"/> while it runs.</summary>
        [IpcMethod(3)]
        Status AppExitStatus(ulong app, out ulong code);

        /// <summary>Any app: its own program name.</summary>
        [IpcMethod(4)]
        Status WhoAmI(out string name);
    }
}
