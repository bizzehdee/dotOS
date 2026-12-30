using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>
    /// The Permissions subsystem (#213): it keeps what the owner decided about apps, asks them, and says when something changed. It decides nothing by itself and holds none
    /// of what it is asked about: whoever hands that out, which is ApiNative, asks here first and takes it back when told. No app can reach it. When a call fails, the app
    /// gets nothing.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IPermissions
    {
        public const ushort Protocol = 0x0024;

        /// <summary>ApiNative: the first four calls.</summary>
        public const ulong ApiNativeBadge = 1;

        /// <summary>The shell, and Init in its tests: the last two.</summary>
        public const ulong OwnerBadge = 2;

        /// <summary>Which of <paramref name="declared"/> the app may use now. Never one that is asked for (<see cref="PermissionList.Asked"/>).</summary>
        [IpcMethod(1)]
        Status Allowed(string app, AppPermissions declared, out AppPermissions allowed);

        /// <summary>
        /// Whether the app may use a permission that is asked for. An answer counts for exactly <paramref name="what"/> it was about, such as the ports. With a
        /// <paramref name="question"/> the owner is asked when they have not decided: <see cref="Status.WouldBlock"/> until then. Without one that is
        /// <see cref="Status.NotFound"/>. <see cref="Status.MissingRights"/> after a no, and until the app starts anew when there was no answer. Anything else means that
        /// nobody knows.
        /// </summary>
        /// <param name="run">The number of this run of the app, for <see cref="EndRun"/>.</param>
        [IpcMethod(2)]
        Status Ask(string app, ulong run, AppPermissions permission, string what, string question);

        /// <summary>The run is over, and with it what was allowed only for that.</summary>
        [IpcMethod(3)]
        Status EndRun(ulong run);

        /// <summary>Bit 1 is signalled after each change that can take something from an app. In place of an earlier one.</summary>
        [IpcMethod(4)]
        Status Watch(Notification changed);

        /// <summary>What the owner decided. <paramref name="what"/> as with <see cref="Ask"/>, and empty for the others.</summary>
        [IpcMethod(5)]
        Status StateOf(string app, AppPermissions permission, string what, out PermissionState state);

        /// <summary>
        /// The owner's decision: <see cref="PermissionState.Allowed"/>, <see cref="PermissionState.Refused"/> or, to be asked again, <see cref="PermissionState.NotDecided"/>.
        /// Anything but <see cref="Status.Ok"/> and <see cref="Status.InvalidArgument"/> means that it counts, but is forgotten when the system stops.
        /// </summary>
        [IpcMethod(6)]
        Status Decide(string app, AppPermissions permission, string what, PermissionState state);
    }
}
