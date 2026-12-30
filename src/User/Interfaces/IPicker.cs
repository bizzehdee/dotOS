using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>What an app will be able to do with what the person picks (#186).</summary>
    public enum PickKind : byte
    {
        /// <summary>Read one file.</summary>
        Read = 0,

        /// <summary>Read one file and change it.</summary>
        Change = 1,

        /// <summary>Write a file, new or in place of one, and read it.</summary>
        Save = 2,

        /// <summary>Read and change all that is in a folder.</summary>
        Folder = 3,
    }

    /// <summary>
    /// The Picker subsystem (#186): it asks the person for a file in a window of its own, and opens what they picked. Only ApiNative has a capability to it, and says which app
    /// asks. Whoever gets the answer has that one file or folder, whatever else there is.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IPicker
    {
        public const ushort Protocol = 0x0025;

        /// <summary>ApiNative's, the only one.</summary>
        public const ulong ApiNativeBadge = 1;

        /// <summary>Signalled when there is an answer.</summary>
        public const ulong DoneBit = 1UL << 12;

        /// <summary>As the <c>app</c> of <see cref="End"/>: all of them, for an ApiNative that was started again.</summary>
        public const ulong AllApps = 0;

        /// <summary>The number of files and folders that one app can have open at once.</summary>
        public const int MaxOpen = 8;

        /// <summary>Asks for this run of an app; the results are those of <see cref="INativeApi.PickFile"/>.</summary>
        [IpcMethod(1)]
        Status Ask(ulong app, string appName, PickKind kind, string name, Notification done);

        /// <summary>As <see cref="INativeApi.Picked"/>.</summary>
        [IpcMethod(2)]
        Status Take(ulong app, out Endpoint session, out string name);

        /// <summary>The app has ended: its question goes, and all that it had open is closed.</summary>
        [IpcMethod(3)]
        Status End(ulong app);
    }
}
