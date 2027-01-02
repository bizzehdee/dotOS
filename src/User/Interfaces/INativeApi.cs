using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>
    /// The Native API subsystem (#49, plan §2 "Application API layers"): it starts apps whose image names the native
    /// subsystem, through the Process subsystem since #56, gives each its own endpoint to it and its own Name identity, and
    /// watches them end. Init calls with <see cref="InitBadge"/>; each app calls with the badge ApiNative gave it, which is
    /// also its id. Method 1 (UsePrograms, #49) went with #56: Process holds the programs.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface INativeApi
    {
        /// <summary>The protocol number on the wire (wiki page Name-service).</summary>
        public const ushort Protocol = 0x0002;

        /// <summary>Init's badge on ApiNative's endpoint; apps' badges start at 2^32.</summary>
        public const ulong InitBadge = 1;

        /// <summary>The shell's (#78), which may start apps and hear how they ended.</summary>
        public const ulong ShellBadge = 2;

        /// <summary>The desktop (#97), which starts apps too, and has windows and fonts as they do.</summary>
        public const ulong DesktopBadge = 3;

        /// <summary>Software (#98), which has the same for its window, and starts <c>fetch</c>.</summary>
        public const ulong SoftwareBadge = 4;

        /// <summary>Picker (#186), which has windows and fonts as apps do, and nothing else here.</summary>
        public const ulong PickerBadge = 5;

        /// <summary>Files (#99), which has the same as Picker.</summary>
        public const ulong FilesBadge = 6;

        /// <summary>Settings (#99), which has the same, and hears which apps there are and what they ask for.</summary>
        public const ulong SettingsBadge = 7;

        /// <summary>The first of the Terminals (#99), which each have a badge of their own (<see cref="SystemPrograms.MostTerminals"/>) and the same as Picker.</summary>
        public const ulong TerminalBadge = 8;

        /// <summary>The first of the shells in those, in the same order: each as <see cref="ShellBadge"/>, but what it starts has its Terminal for a console.</summary>
        public const ulong TerminalShellBadge = 16;

        /// <summary>The Debug subsystem's (#204), which has <see cref="StartForDebugging"/> and nothing else here.</summary>
        public const ulong DebugBadge = 32;

        /// <summary>The names in the frames of their windows. An app can be called so too; the desktop only goes by them to bring a window to the front.</summary>
        public const string SoftwareName = "software";

        public const string FilesName = "files";

        public const string SettingsName = "settings";

        public const string TerminalName = "terminal";

        /// <summary>
        /// Init and the shell: starts the program <paramref name="name"/> as an app with <paramref name="arguments"/>; bit 1 of
        /// <paramref name="ended"/> is signalled when it ends. It is one of the initrd's or, when that has none by the name, an installed one
        /// (<see cref="IPackages"/>). <paramref name="app"/> is its id, for <see cref="AppExitStatus"/>.
        /// </summary>
        [IpcMethod(2)]
        Status StartApp(string name, string arguments, Notification ended, out ulong app);

        /// <summary>Init and the shell: how app <paramref name="app"/> ended, after which it is forgotten; <see cref="Status.WouldBlock"/> while it runs.</summary>
        [IpcMethod(3)]
        Status AppExitStatus(ulong app, out ulong code);

        /// <summary>Any app: its own program name.</summary>
        [IpcMethod(4)]
        Status WhoAmI(out string name);

        /// <summary>
        /// Init only, once (#59): ApiNative's capabilities to Time and Console (a client's), each with Duplicate and Revoke, copies of which go to an app whose manifest declares the service.
        /// </summary>
        [IpcMethod(5)]
        Status UseServices(Endpoint time, Endpoint console);

        /// <summary>
        /// Init only, once (#60): ApiNative's capabilities to Log and Config, each with the app delegator's bit, to mint every
        /// app's writer (<c>app.&lt;name&gt;</c>) and section (from its manifest's settings).
        /// </summary>
        [IpcMethod(6)]
        Status UseLogAndConfig(Endpoint log, Endpoint config);

        /// <summary>App: its own Log writer, recorded as <c>app.&lt;name&gt;</c> (#60).</summary>
        [IpcMethod(7)]
        Status Log(out Endpoint writer);

        /// <summary>App: its own Config section, with the settings its manifest declares (#60).</summary>
        [IpcMethod(8)]
        Status Config(out Endpoint section);

        /// <summary>
        /// Init only, once (#74): ApiNative's capabilities to FileSystem with <see cref="ServiceRoles.AppData"/> and with <see cref="ServiceRoles.SharedFiles"/> (#227). What an earlier ApiNative had
        /// open for its apps is closed when one first asks for its directory.
        /// </summary>
        [IpcMethod(9)]
        Status UseFiles(Endpoint files, Endpoint shared);

        /// <summary>
        /// App: a session (<see cref="IFileSystem"/>) to its own directory <c>/Data/&lt;name&gt;</c>, made when it is missing (#74), to read,
        /// and to write when its manifest's <c>data</c> has <c>write</c> and the owner did not take that away (#227): otherwise a change gives <see cref="Status.MissingRights"/>. Each call gives one of its own; all count against the app's limit, and end with the app. <see cref="Status.NotFound"/> while there is
        /// no system volume, <see cref="Status.WouldBlock"/> when it is busy: try again shortly; <see cref="Status.InvalidArgument"/> when the
        /// app's name is none for a directory.
        /// </summary>
        [IpcMethod(10)]
        Status Data(out Endpoint session);

        /// <summary>Init only, once (#78): the Package subsystem with <see cref="IPackages.ApiNativeBadge"/>, for installed apps.</summary>
        [IpcMethod(11)]
        Status UsePackages(Endpoint packages);

        /// <summary>What an app's notification gets when it should end (<see cref="WatchClosing"/>).</summary>
        public const ulong ClosingBit = 1;

        /// <summary>
        /// App (#79): signals <paramref name="closing"/> when the machine is about to stop. The app has 5 s from then on to end by itself. One
        /// that did not ask is ended at once.
        /// </summary>
        [IpcMethod(12)]
        Status WatchClosing(Notification closing);

        /// <summary>
        /// Init only (#79): ends every app, those that asked to hear of it after the time they have, and starts none from now on. Returns when
        /// they have ended, or after a few seconds more.
        /// </summary>
        [IpcMethod(13)]
        Status CloseApps();

        /// <summary>Init only, once (#90): ApiNative's capability to Network with <see cref="ServiceRoles.AppNetwork"/>.</summary>
        [IpcMethod(14)]
        Status UseNetwork(Endpoint network);

        /// <summary>
        /// App: its session at Network (<see cref="IAppNetwork"/>), with what the owner lets it have. They are asked about each part of <paramref name="wanted"/> that is in its
        /// manifest and not decided (#223): <see cref="Status.WouldBlock"/> until they answer, and while another call of the app's is under way.
        /// <see cref="Status.NotFound"/> when its manifest has nothing of that, <see cref="Status.MissingRights"/> when it may have no network at all.
        /// </summary>
        /// <param name="allowed">Everything that it may reach, asked for now or before.</param>
        [IpcMethod(15)]
        Status Network(AppAccess wanted, out Endpoint session, out AppAccess allowed);

        /// <summary>
        /// App (#91): whether it may let others connect to it, at the ports in its manifest. The owner is asked the first time (<see cref="IPermissions"/>):
        /// <see cref="Status.WouldBlock"/> until they answer, then <see cref="Status.Ok"/> or <see cref="Status.MissingRights"/>. After Ok its session allows it.
        /// </summary>
        [IpcMethod(16)]
        Status AllowListening();

        /// <summary>Init and the shell: the name of the app at <paramref name="index"/> of those that run; <see cref="Status.NotFound"/> past the last.</summary>
        [IpcMethod(17)]
        Status RunningApp(uint index, out string name);

        /// <summary>Any app: whose word counts for who a server is (#93), as <see cref="IPackages.TrustedRoot"/> has it.</summary>
        [IpcMethod(20)]
        Status TrustedRoot(System.ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue);

        /// <summary>Init only, once (#95): ApiNative's capability to Display with <see cref="ServiceRoles.AppDisplay"/>, on a machine with a screen.</summary>
        [IpcMethod(21)]
        Status UseDisplay(Endpoint display);

        /// <summary>
        /// App (#95): its session at Display (<see cref="IAppDisplay"/>). <see cref="Status.NotFound"/> unless its manifest's <c>services</c> have <c>gui</c>, and on a
        /// machine without a screen; <see cref="Status.WouldBlock"/> while there is none yet.
        /// </summary>
        /// <param name="returned">Gets <see cref="ReturnedBit"/> when Display or the file dialog was started again (#218). The one of the last call counts.</param>
        [IpcMethod(22)]
        Status Gui(Notification returned, out Endpoint session);

        public const ulong ReturnedBit = 1UL << 14;

        /// <summary>Init only (#218): Display or Picker was started again. Whoever has windows is told.</summary>
        [IpcMethod(31)]
        Status ServiceReturned();

        /// <summary>Init only (#99): the console of the Terminal with this number, as <see cref="UseServices"/>, instead of an earlier one.</summary>
        [IpcMethod(32)]
        Status UseTerminal(uint number, Endpoint console);

        /// <summary>Init only, once for each (#96): a font file for apps. The memory is ApiNative's when it is Ok.</summary>
        [IpcMethod(23)]
        Status UseFont(FontKind kind, MemoryObject font, uint length);

        /// <summary>
        /// App (#96): a copy of a font file, for which the app pays: <see cref="Status.QuotaExceeded"/> or no memory when it cannot. <see cref="Status.NotFound"/> on a machine
        /// without a screen.
        /// </summary>
        [IpcMethod(24)]
        Status Font(FontKind kind, out MemoryObject font, out uint length);

        // 18 and 19 were the network's own decisions (#91), before there were permissions.

        /// <summary>
        /// Init only (#213): Permissions with <see cref="IPermissions.ApiNativeBadge"/>, also again each time that was started anew. Until then an app gets nothing that the
        /// owner can refuse.
        /// </summary>
        [IpcMethod(25)]
        Status UsePermissions(Endpoint permissions);

        /// <summary>
        /// App (#213): a capability to Time or Console, for one that did not get it when it started or lost it. <see cref="Status.NotFound"/> unless its manifest declares the
        /// service, <see cref="Status.MissingRights"/> when the owner took it away.
        /// </summary>
        [IpcMethod(26)]
        Status Service(AppPermissions service, out Endpoint endpoint);

        /// <summary>
        /// Init and the shell (#213): what an app's manifest asks for, and with whom and where it would listen, which is what an answer about
        /// <see cref="AppPermissions.Listen"/> is about.
        /// </summary>
        [IpcMethod(27)]
        Status DeclaredBy(string name, out AppPermissions declared, out string listening);

        /// <summary>Init only (#186): Picker, once; on a machine with a desktop.</summary>
        [IpcMethod(28)]
        Status UsePicker(Endpoint picker);

        /// <summary>
        /// App (#186): asks the person for a file or folder outside its own directory, and returns at once. <see cref="Status.NotFound"/> unless its manifest's
        /// <c>services</c> have <c>gui</c>, and on a machine without a desktop; <see cref="Status.MissingRights"/> when the owner took its windows away;
        /// <see cref="Status.AlreadyExists"/> while it asks already, <see cref="Status.QuotaExceeded"/> when it has too many open or too many apps ask.
        /// </summary>
        /// <param name="name">What to call a file that is saved, as a proposal; may be empty.</param>
        /// <param name="done"><see cref="IPicker.DoneBit"/> is signalled when <see cref="Picked"/> has the answer.</param>
        [IpcMethod(29)]
        Status PickFile(PickKind kind, string name, Notification done);

        /// <summary>
        /// App (#186): the answer, once: a session to what was picked, and its name without where it is. <see cref="Status.WouldBlock"/> while the person chooses,
        /// <see cref="Status.NotFound"/> when they picked nothing or were not asked.
        /// </summary>
        [IpcMethod(30)]
        Status Picked(out Endpoint session, out string name);

        /// <summary>
        /// App (#227): a session to the directory <c>/Shared</c>, which apps have in common, with what the owner lets it have of <paramref name="wanted"/>. They are asked about each
        /// part that is in its manifest and not decided: <see cref="Status.WouldBlock"/> until they answer, and while another such call of the app's is under way.
        /// <see cref="Status.NotFound"/> when its manifest has nothing of that, and while there is no system volume; <see cref="Status.MissingRights"/> when it may have
        /// nothing. When the owner takes something away the session ends with all that was opened through it.
        /// </summary>
        /// <param name="allowed">What the session can do.</param>
        [IpcMethod(33)]
        Status SharedData(FileRights wanted, out Endpoint session, out FileRights allowed);

        /// <summary>
        /// The shells only (#228): as <see cref="StartApp"/>, for a command that is to work on what somebody typed, and gives it nothing but that. <see cref="Status.NotFound"/> when
        /// the system itself has no such program: an installed one never gets it.
        /// </summary>
        /// <param name="text">What else was typed; a program's arguments could not hold all of it.</param>
        /// <param name="files">A session of <see cref="IFileSystem.OpenNames"/>, ApiNative's from now on, which it closes when the program has ended or did not start.</param>
        [IpcMethod(34)]
        Status StartCommand(string name, string text, Notification ended, Endpoint files, out ulong app);

        /// <summary>Such a command: what it was given; <see cref="Status.NotFound"/> for any other app.</summary>
        [IpcMethod(35)]
        Status Handed(out Endpoint files, out string text);

        /// <summary>
        /// Debug only, in developer mode (#204): as <see cref="StartApp"/>, but the app waits before its first instruction until Debug has opened it, as
        /// <see cref="IProcessService.DebugStart"/> says. It is not started again when it crashes, and nobody is told how it ended.
        /// </summary>
        /// <param name="process">Its number for <see cref="IProcessService.DebugOpen"/>.</param>
        [IpcMethod(36)]
        Status StartForDebugging(string name, string arguments, out ulong process);
    }
}
