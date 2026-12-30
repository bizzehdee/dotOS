using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.ApiNative
{
    /// <summary>
    /// <see cref="INativeApi"/> (#49). An app is started through the Process subsystem (#56), only when its image names the
    /// native subsystem, with two capabilities: its own endpoint to ApiNative, badged with its id, and a Name identity
    /// Name minted for it, both Send only. A thread per app waits for Process to signal its end, reads its exit code from
    /// Process, records it and signals Init. Every capability a refused call brought is closed. Since #58 it supervises: an
    /// app whose manifest says <c>restart = on-crash</c> is started again after a crash (a fault, or the runtime's failure
    /// code), under the supervisors' <see cref="RestartPolicy"/>, and Init hears only of its final end.
    /// </summary>
    internal sealed class NativeApiService : INativeApi
    {
        // Each app's CPU weight, carved from ApiNative's; its memory, threads and capabilities come from its manifest (#59).
        private const ulong AppCpuWeight = 32;
        private const ulong BytesPerMiB = 1024 * 1024;
        private const ulong EndedBit = 1;
        private const ulong LookNanoseconds = 1_000_000_000;    // whether the person wants an app stopped
        private const ulong ClosingNanoseconds = 5_000_000_000;
        private const ulong KillingNanoseconds = 3_000_000_000;
        private const ulong CloseLookMilliseconds = 20;
        private const int MaxManifestBytes = 4096;
        private const ulong RuntimeFailureExitCode = 255;

        private static Lock s_lock;

        private readonly Endpoint _endpoint;
        private readonly NameServiceProxy _names;
        private readonly ProcessServiceProxy _process;
        private readonly AppTable _apps = new AppTable();
        private Endpoint _time;                                         // to give to apps (#59)
        private AppConsole _console;
        private readonly AppConsole[] _terminals = new AppConsole[SystemPrograms.MostTerminals];       // those of the shells in windows (#99); under the lock
        private readonly System.Collections.Generic.List<AppRun> _runs = new System.Collections.Generic.List<AppRun>();
        private LogProxy _log;                                          // ApiNative's own writer: app delegator, reporter, auditor (#60)
        private Endpoint _files;                                        // FileSystem, as /Data (#74)
        private readonly AppScreens _screens = new AppScreens();
        private readonly ScreenRun[] _programs =                       // no apps, but they have windows and fonts (#97, #98, #99)
        {
            new ScreenRun(INativeApi.DesktopBadge, "desktop"), new ScreenRun(INativeApi.SoftwareBadge, INativeApi.SoftwareName), new ScreenRun(INativeApi.PickerBadge, "file-dialog"),
            new ScreenRun(INativeApi.FilesBadge, INativeApi.FilesName), new ScreenRun(INativeApi.SettingsBadge, INativeApi.SettingsName),
            new ScreenRun(INativeApi.TerminalBadge, INativeApi.TerminalName), new ScreenRun(INativeApi.TerminalBadge + 1, INativeApi.TerminalName),
            new ScreenRun(INativeApi.TerminalBadge + 2, INativeApi.TerminalName), new ScreenRun(INativeApi.TerminalBadge + 3, INativeApi.TerminalName),
        };

        private IPicker _picker;                    // under the lock, as the next
        private ulong _lastPicks;
        private readonly AppFonts _fonts = new AppFonts();
        private readonly AppGrants _grants = new AppGrants();           // what the owner lets apps have (#213)
        private readonly AppNetworks _networks;
        private Notification _changed;                                  // when that is another
        private Endpoint _packages;                                     // Package, for installed apps (#78)
        private bool _isCleaning;                                       // what an earlier ApiNative had open is being closed
        private bool _isClean;
        private volatile bool _isClosing;                               // the machine is about to stop (#79)
        private ConfigProxy _config;                                    // with the app delegator's bit (#60)

        /// <param name="endpoint">ApiNative's own endpoint, with Duplicate, Send and Transfer, to badge each app's.</param>
        /// <param name="names">A Name capability whose badge is a delegator, to mint each app's identity.</param>
        /// <param name="process">A Process capability, to start apps through.</param>
        public NativeApiService(Endpoint endpoint, NameServiceProxy names, ProcessServiceProxy process)
        {
            _endpoint = endpoint;
            _names = names;
            _process = process;
            _networks = new AppNetworks(_grants);
        }

        public Status StartApp(string name, string arguments, Notification ended, out ulong app)
        {
            app = 0;
            if (!MayStart(IpcServer.CallerBadge))
            {
                ended.Close();
                return Status.MissingRights;
            }

            if (_isClosing)
            {
                ended.Close();
                return Status.WouldBlock;
            }

            // The manifest says what the app may hold; the policy bounds it (#59). Process checks it was signed with the app.
            var fetched = FindManifest(name, out var program, out var manifest, out _);       // what is wrong with one that is not known, Process says
            if (fetched != Status.Ok)
            {
                ended.Close();
                return fetched;
            }

            s_lock.Enter();
            var slot = _apps.TryAdd(name, out var badge);
            s_lock.Exit();
            if (slot < 0)
            {
                if (program.IsValid)
                    program.Close();
                ended.Close();
                return Status.QuotaExceeded;
            }

            // Before it runs, since it may ask for any of this at once (#163).
            var run = new AppRun(name, arguments, badge, manifest, ConsoleOf(IpcServer.CallerBadge)) { Program = program, IsInstalled = program.IsValid };
            var status = Start(run, () =>
            {
                MintLogAndConfig(run);
                s_lock.Enter();
                _runs.Add(run);
                s_lock.Exit();
            }, out var process, out var appEnded);
            if (status != Status.Ok)
            {
                s_lock.Enter();
                _runs.Remove(run);
                _apps.Remove(slot);
                s_lock.Exit();
                CloseLogAndConfig(run);
                ended.Close();
                return status;
            }

            run.Process = process;
            Thread.Start(() => Watch(run, process, appEnded, slot, ended));
            app = badge;
            return Status.Ok;
        }

        public Status AppExitStatus(ulong app, out ulong code)
        {
            code = 0;
            if (!MayStart(IpcServer.CallerBadge))
                return Status.MissingRights;
            s_lock.Enter();
            var status = _apps.TakeExitStatus(app, out code);
            s_lock.Exit();
            return status;
        }

        public Status UseServices(Endpoint time, Endpoint console)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge || _time.IsValid)
            {
                time.Close();
                console.Close();
                return Status.MissingRights;
            }

            _time = time;
            _console = new AppConsole(console);
            return Status.Ok;
        }

        public Status UseTerminal(uint number, Endpoint console)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge || number >= (uint)_terminals.Length)
            {
                console.Close();
                return IpcServer.CallerBadge != INativeApi.InitBadge ? Status.MissingRights : Status.InvalidArgument;
            }

            s_lock.Enter();
            // An app that was started in the earlier one runs on without it.
            _terminals[number]?.End();
            _terminals[number] = new AppConsole(console);
            s_lock.Exit();
            return Status.Ok;
        }

        private AppConsole ConsoleOf(ulong starter)
        {
            var number = starter - INativeApi.TerminalShellBadge;
            if (number >= SystemPrograms.MostTerminals)
                return _console;
            s_lock.Enter();
            var console = _terminals[number];
            s_lock.Exit();
            return console;
        }

        public Status UseLogAndConfig(Endpoint log, Endpoint config)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge || _log != null)
            {
                log.Close();
                config.Close();
                return Status.MissingRights;
            }

            _log = new LogProxy(log);
            _config = new ConfigProxy(config);
            return Status.Ok;
        }

        public Status UseFiles(Endpoint files)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge || _files.IsValid)
            {
                files.Close();
                return Status.MissingRights;
            }

            _files = files;
            return Status.Ok;
        }

        public Status UseNetwork(Endpoint network)
        {
            if (IpcServer.CallerBadge == INativeApi.InitBadge && _networks.Use(new NetworkProxy(network)))
                return Status.Ok;
            network.Close();
            return Status.MissingRights;
        }

        public Status UsePermissions(Endpoint permissions)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge)
            {
                permissions.Close();
                return Status.MissingRights;
            }

            var status = Status.Ok;
            if (!_changed.IsValid)
            {
                _changed = Notification.Create(out status);
                if (status == Status.Ok && Thread.Start(FollowGrants) == null)
                    status = Status.QuotaExceeded;
            }

            if (status == Status.Ok)
                status = _grants.Use(new PermissionsProxy(permissions), _changed);
            // One that was started anew may say something else.
            _changed.Signal(EndedBit);
            return status;
        }

        public Status Service(AppPermissions service, out Endpoint endpoint)
        {
            endpoint = default;
            var run = RunOfCaller(out _);
            if (run == null || service is not (AppPermissions.Time or AppPermissions.Console))
                return run == null ? Status.MissingRights : Status.InvalidArgument;
            var status = Lend(run, service == AppPermissions.Time ? 0 : 1, out endpoint);
            if (status != Status.Ok)
                return status;
            IpcServer.ReleaseAfterReply(endpoint.Handle);
            Check(run);
            return Status.Ok;
        }

        public Status DeclaredBy(string name, out AppPermissions declared, out string listening)
        {
            declared = AppPermissions.None;
            listening = string.Empty;
            if (IpcServer.CallerBadge is not (INativeApi.InitBadge or INativeApi.SettingsBadge) && !IsShell(IpcServer.CallerBadge))
                return Status.MissingRights;
            var status = FindManifest(name ?? string.Empty, out var program, out var manifest, out var isKnown);
            if (program.IsValid)
                program.Close();
            if (!isKnown || status != Status.Ok)
                return isKnown ? status : Status.NotFound;
            declared = manifest.Permissions;
            listening = manifest.NetworkText;
            return Status.Ok;
        }

        // Time or Console for an app, as its own copy of one that is kept here, with which it can be taken back.
        private Status Lend(AppRun run, int index, out Endpoint copy)
        {
            copy = default;
            var permission = index == 0 ? AppPermissions.Time : AppPermissions.Console;
            if ((run.Manifest.Permissions & permission) == 0 || (index == 0 ? !_time.IsValid : run.Console == null))
                return Status.NotFound;
            if ((_grants.Allowed(run.Name, run.Manifest) & permission) == 0)
                return Status.MissingRights;
            var status = Status.Ok;
            s_lock.Enter();
            // Console tells apps apart by the badge (#216): what is typed for one is not for another.
            if (!run.Lent[index].IsValid)
                run.Lent[index] = index == 0 ? _time.ForLending(0, out status) : run.Console.Lend(run.Badge, out status);
            if (status == Status.Ok)
                copy = run.Lent[index].Duplicate(Rights.Send | Rights.Transfer, out status);
            s_lock.Exit();
            return status;
        }

        // Takes from an app that runs what the owner does not let it have any more (#213). It is gone when this returns.
        private void Check(AppRun run)
        {
            if (!_grants.TryAllowed(run.Name, run.Manifest, out var allowed))
                return;
            if ((allowed & AppPermissions.Time) == 0)
                TakeBack(run, 0);
            if ((allowed & AppPermissions.Console) == 0 && TakeBack(run, 1))
                EndReading(run);
            if ((allowed & AppPermissions.Gui) == 0)
            {
                _screens.End(run.Screen);
                EndPicks(TakePicks(run));
            }

            _networks.Check(run.Network, run.Manifest);
        }

        // What the app reads at its console is over. The call is not under the lock.
        private static void EndReading(AppRun run)
        {
            s_lock.Enter();
            var own = run.Console.LendOwn(out var status);
            s_lock.Exit();
            if (status != Status.Ok)
                return;
            new ConsoleProxy(own).EndApp(run.Badge);
            own.Close();
        }

        private static bool TakeBack(AppRun run, int index)
        {
            s_lock.Enter();
            var lent = run.Lent[index];
            run.Lent[index] = default;
            s_lock.Exit();
            if (!lent.IsValid)
                return false;
            lent.Revoke();
            lent.Close();
            return true;
        }

        private void FollowGrants()
        {
            while (_changed.Wait(out _) == Status.Ok)
            {
                s_lock.Enter();
                var runs = _runs.ToArray();
                s_lock.Exit();
                foreach (var run in runs)
                    Check(run);
            }
        }

        public Status Network(AppAccess wanted, out Endpoint session, out AppAccess allowed)
        {
            session = default;
            allowed = AppAccess.None;
            var run = RunOfCaller(out var manifest);
            if (run != null)
                run.HasAsked = true;
            var status = run == null ? Status.MissingRights : _networks.Open(run.Network, manifest, wanted, out session, out allowed);
            if (session.IsValid)
                IpcServer.ReleaseAfterReply(session.Handle);
            return status;
        }

        public Status UseDisplay(Endpoint display)
        {
            if (IpcServer.CallerBadge == INativeApi.InitBadge && _screens.Use(new DisplayProxy(display)))
                return Status.Ok;
            display.Close();
            return Status.MissingRights;
        }

        // Null for an app, and for who has no windows.
        private ScreenRun CallingProgram()
        {
            foreach (var program in _programs)
            {
                if (program.App == IpcServer.CallerBadge)
                    return program;
            }

            return null;
        }

        public Status ServiceReturned()
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge)
                return Status.MissingRights;
            _screens.TellReturned();
            return Status.Ok;
        }

        public Status Gui(Notification returned, out Endpoint session)
        {
            session = default;
            var run = RunOfCaller(out var manifest);
            var own = CallingProgram();
            var status = !returned.IsValid ? Status.InvalidArgument
                : own != null || run == null ? (own != null ? Status.Ok : Status.MissingRights)
                : (manifest.Services & AppServices.Gui) == 0 ? Status.NotFound
                : (_grants.Allowed(run.Name, manifest) & AppPermissions.Gui) == 0 ? Status.MissingRights
                : Status.Ok;
            if (status == Status.Ok)
                status = _screens.Open(own ?? run.Screen, returned, out session);
            else if (returned.IsValid)
                returned.Close();
            // It may have been taken away just now.
            if (run != null && session.IsValid)
                Check(run);
            if (session.IsValid)
                IpcServer.ReleaseAfterReply(session.Handle);
            return status;
        }

        public Status UsePicker(Endpoint picker)
        {
            s_lock.Enter();
            var isFirst = IpcServer.CallerBadge == INativeApi.InitBadge && _picker == null;
            if (isFirst)
                _picker = new PickerProxy(picker);
            s_lock.Exit();
            if (!isFirst)
            {
                picker.Close();
                return Status.MissingRights;
            }

            // Those that an ApiNative before this one asked for: their apps ended with it. Init does not wait for that.
            Thread.Start(() => _picker.End(IPicker.AllApps));
            return Status.Ok;
        }

        public Status PickFile(PickKind kind, string name, Notification done)
        {
            var run = RunOfCaller(out var manifest);
            var status = run == null ? Status.MissingRights
                : (manifest.Services & AppServices.Gui) == 0 || _picker == null ? Status.NotFound
                : (_grants.Allowed(run.Name, manifest) & AppPermissions.Gui) == 0 ? Status.MissingRights
                : Status.Ok;
            if (status == Status.Ok)
            {
                // Another number for each run: what is ended for one that has gone is not the next one's.
                s_lock.Enter();
                if (run.Picks == 0)
                    run.Picks = ++_lastPicks;
                var picks = run.Picks;
                s_lock.Exit();
                _screens.ExpectFileDialog(run.Screen);
                status = _picker.Ask(picks, run.Name, kind, name, done);
                s_lock.Enter();
                var isOver = run.Picks != picks;
                s_lock.Exit();
                if (isOver)
                    EndPicks(picks);
                else
                    Check(run);
            }

            if (done.IsValid)
                done.Close();
            return status;
        }

        public Status Picked(out Endpoint session, out string name)
        {
            session = default;
            name = string.Empty;
            s_lock.Enter();
            var run = RunOf(IpcServer.CallerBadge);
            var picks = run?.Picks ?? 0;
            s_lock.Exit();
            var status = run == null ? Status.MissingRights : picks == 0 ? Status.NotFound : _picker.Take(picks, out session, out name);
            if (session.IsValid)
                IpcServer.ReleaseAfterReply(session.Handle);
            return status;
        }

        // The number of what a run picked, which it has no more; 0 when it never asked.
        private static ulong TakePicks(AppRun run)
        {
            s_lock.Enter();
            var picks = run.Picks;
            run.Picks = 0;
            s_lock.Exit();
            return picks;
        }

        private void EndPicks(ulong picks)
        {
            if (picks != 0)
                _picker.End(picks);
        }

        public Status UseFont(FontKind kind, MemoryObject font, uint length)
        {
            if (IpcServer.CallerBadge == INativeApi.InitBadge && _fonts.Use(kind, font, length))
                return Status.Ok;
            font.Close();
            return Status.MissingRights;
        }

        public Status Font(FontKind kind, out MemoryObject font, out uint length)
        {
            font = default;
            length = 0;
            var status = RunOfCaller(out _) == null && CallingProgram() == null ? Status.MissingRights : _fonts.Copy(kind, out font, out length);
            // It stays here when the app cannot pay for it.
            if (font.IsValid)
                IpcServer.ReleaseAfterReply(font.Handle);
            return status;
        }

        public Status AllowListening()
        {
            var run = RunOfCaller(out var manifest);
            if (run == null)
                return Status.MissingRights;
            run.HasAsked = true;
            return _networks.AllowListening(run.Network, manifest);
        }

        public Status RunningApp(uint index, out string name)
        {
            name = string.Empty;
            if (!MayStart(IpcServer.CallerBadge) && IpcServer.CallerBadge != INativeApi.SettingsBadge)
                return Status.MissingRights;
            s_lock.Enter();
            var isThere = index < (uint)_runs.Count;
            if (isThere)
                name = _runs[(int)index].Name;
            s_lock.Exit();
            return isThere ? Status.Ok : Status.NotFound;
        }

        private AppRun RunOfCaller(out AppManifest manifest)
        {
            s_lock.Enter();
            var run = RunOf(IpcServer.CallerBadge);
            manifest = run?.Manifest;
            s_lock.Exit();
            return run;
        }

        // The manifest of a program of the initrd or else of an installed app, and that one's program.
        private Status FindManifest(string name, out MemoryObject program, out AppManifest manifest, out bool isKnown)
        {
            program = default;
            manifest = AppManifest.Default;
            var found = _process.Manifest(name, out var text);
            var status = found == Status.Ok ? Check(name, text, out manifest)
                : found == Status.NotFound && _packages.IsValid ? Fetch(name, out program, out manifest)
                : Status.Ok;
            isKnown = found == Status.Ok || program.IsValid || status != Status.Ok;
            return status;
        }

        public Status UsePackages(Endpoint packages)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge || _packages.IsValid)
            {
                packages.Close();
                return Status.MissingRights;
            }

            _packages = packages;
            return Status.Ok;
        }

        public Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue)
        {
            key = Array.Empty<byte>();
            notAfter = lastIssue = 0;
            return _packages.IsValid ? new PackagesProxy(_packages).TrustedRoot(subjectHash, index, out key, out notAfter, out lastIssue) : Status.WouldBlock;
        }

        private static bool MayStart(ulong badge) => badge is INativeApi.InitBadge or INativeApi.DesktopBadge or INativeApi.SoftwareBadge || IsShell(badge);

        private static bool IsShell(ulong badge) => badge == INativeApi.ShellBadge || badge - INativeApi.TerminalShellBadge < SystemPrograms.MostTerminals;

        // What an app asks for, when it may have that.
        private Status Check(string name, string text, out AppManifest manifest)
        {
            if (!AppManifest.TryParse(text, out manifest, out var problem))
            {
                Debug.Print("" + name + "'s manifest is refused: " + problem);
                return Status.InvalidArgument;
            }

            var refusal = AppPolicy.Refusal(manifest);
            if (refusal == null)
                return Status.Ok;
            Debug.Print("" + name + " is refused by policy: " + refusal);
            _log?.Audit("refused app " + name + " by policy: " + refusal);
            return Status.MissingRights;
        }

        // An installed app's program (#78) and what its manifest asks for, neither of them verified yet: Process does that with both.
        private Status Fetch(string name, out MemoryObject program, out AppManifest manifest)
        {
            manifest = AppManifest.Default;
            var status = new PackagesProxy(_packages).Program(name, out program);
            if (status != Status.Ok)
                return status;
            var archive = ProgramArchive.Open(program, out status);
            var bytes = archive?.Read(name + ".manifest", MaxManifestBytes);
            archive?.Detach();
            if (status == Status.Ok)
                status = bytes == null ? Status.InvalidArgument : Check(name, Text(bytes), out manifest);
            if (status == Status.Ok)
                return status;
            program.Close();
            program = default;
            return status;
        }

        private static string Text(byte[] bytes)
        {
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
                chars[i] = bytes[i] < 0x80 ? (char)bytes[i] : '?';
            return new string(chars);
        }

        public Status Data(out Endpoint session)
        {
            session = default;
            s_lock.Enter();
            var run = RunOf(IpcServer.CallerBadge);
            // One call for each app at a time, so that a slow disk keeps no more threads than there are apps.
            var isBusy = run != null && (run.IsOpening || _isCleaning);
            var isFirst = run != null && !isBusy && !_isClean && _files.IsValid;
            if (run != null && !isBusy)
                run.IsOpening = true;
            _isCleaning |= isFirst;
            var life = run == null ? 0 : run.Life;
            // This call's alone until it is over, so that the app's end does not close it meanwhile.
            var held = default(Endpoint);
            if (run != null && !isBusy)
            {
                held = run.Files;
                run.Files = default;
            }

            s_lock.Exit();
            if (run == null || isBusy)
                return run == null ? Status.MissingRights : Status.WouldBlock;

            if (isFirst)
            {
                // Not when Init gives the capability: that is before it starts FileSystem.
                new FileSystemProxy(_files).Close();
                s_lock.Enter();
                _isClean = true;
                _isCleaning = false;
                s_lock.Exit();
            }

            var status = !_files.IsValid ? Status.NotFound : FileNames.IsSafe(run.Name) ? OpenData(run.Name, ref held, out session) : Status.InvalidArgument;
            s_lock.Enter();
            // The app may have ended meanwhile, and nobody closed this for it.
            var isOver = run.Life != life;
            if (!isOver)
                run.Files = held;
            run.IsOpening = false;
            s_lock.Exit();
            if (isOver)
            {
                EndFiles(held);
                status = status == Status.Ok ? Status.PeerDied : status;
            }

            // The app has its own copy once the reply has gone.
            if (session.IsValid)
                IpcServer.ReleaseAfterReply(session.Handle);
            if (status != Status.Ok)
                session = default;
            return status;
        }

        // A session for the app, opened through the one that is kept for it, so that all count for it and end with it. The kept one is made anew
        // when it was lost with its driver or FileSystem.
        private Status OpenData(string app, ref Endpoint held, out Endpoint session)
        {
            const FileRights all = FileRights.Read | FileRights.Write;
            session = default;
            if (held.IsValid)
            {
                var again = new FileSystemProxy(held).Open(string.Empty, all, FileCreation.Never, out session, out _);
                if (again != Status.PeerDied && again != Status.DeviceRemoved)
                    return again;
                EndFiles(held);
                held = default;
            }

            var data = new FileSystemProxy(_files);
            var status = data.Open(app, all, FileCreation.Never, out var opened, out var isDirectory);
            if (status == Status.NotFound)
            {
                status = data.MakeDirectory(app);
                if (status == Status.Ok || status == Status.AlreadyExists)
                    status = data.Open(app, all, FileCreation.Never, out opened, out isDirectory);
            }

            if (status == Status.Ok && !isDirectory)
                status = Status.WrongType;
            if (status == Status.Ok)
                status = new FileSystemProxy(opened).Open(string.Empty, all, FileCreation.Never, out session, out _);
            if (status == Status.Ok)
                held = opened;
            else
                EndFiles(opened);
            return status;
        }

        // With it goes everything that was opened through it, whoever has it by now.
        private static void EndFiles(Endpoint session)
        {
            if (!session.IsValid)
                return;
            new FileSystemProxy(session).Close();
            session.Close();
        }

        public Status Log(out Endpoint writer) => Pass(run => run.Writer, out writer);

        public Status Config(out Endpoint section) => Pass(run => run.Section, out section);

        // A copy of the calling app's own capability, closed here once the reply has gone.
        private Status Pass(System.Func<AppRun, Endpoint> pick, out Endpoint copy)
        {
            copy = default;
            s_lock.Enter();
            var run = RunOf(IpcServer.CallerBadge);
            s_lock.Exit();
            var held = run == null ? default : pick(run);
            if (!held.IsValid)
                return run == null ? Status.MissingRights : Status.NotFound;
            copy = held.Duplicate(Rights.Send | Rights.Transfer, out var status);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(copy.Handle);
            return status;
        }

        public Status WatchClosing(Notification closing)
        {
            s_lock.Enter();
            var run = RunOf(IpcServer.CallerBadge);
            var before = run?.Closing ?? closing;
            if (run != null)
                run.Closing = closing;
            s_lock.Exit();
            if (before.IsValid)
                before.Close();
            return run == null ? Status.MissingRights : Status.Ok;
        }

        // Looks again and again: an app may be on its way in, or between two lives.
        public Status CloseApps()
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge)
                return Status.MissingRights;
            _isClosing = true;
            var start = Clock.MonotonicNanoseconds;
            while (true)
            {
                var elapsed = Clock.MonotonicNanoseconds - start;
                s_lock.Enter();
                var runs = _runs.ToArray();
                s_lock.Exit();
                if (runs.Length == 0)
                    return Status.Ok;
                if (elapsed >= ClosingNanoseconds + KillingNanoseconds)
                    return Status.TimedOut;
                foreach (var run in runs)
                    Close(run, elapsed >= ClosingNanoseconds);
                Thread.Sleep(CloseLookMilliseconds);
            }
        }

        private void Close(AppRun run, bool isLate)
        {
            s_lock.Enter();
            var process = run.IsKilled ? 0 : run.Process;
            var isAsked = run.Closing.IsValid && !isLate;
            var isFirst = isAsked && !run.IsTold;
            if (isFirst)
            {
                run.IsTold = true;
                run.Closing.Signal(INativeApi.ClosingBit);
            }

            run.IsKilled |= !isAsked && process != 0;
            s_lock.Exit();
            if (isAsked || process == 0)
                return;
            if (isLate)
                Debug.Print(run.Name + " did not end in time");
            _process.Kill(process);
        }

        public Status WhoAmI(out string name)
        {
            s_lock.Enter();
            var status = _apps.NameOf(IpcServer.CallerBadge, out name);
            s_lock.Exit();
            return status;
        }

        // The app's capabilities, made here for Process, which gets copies, so each one closes after its call (#152). Its
        // ApiNative endpoint and Name identity, then Time and Console, each only if its manifest declares it, or an
        // empty slot (#59). Process signals bit 1 of `appEnded`, made here, when the app ends.
        private Status Start(AppRun run, System.Action beforeItRuns, out ulong process, out Notification appEnded)
        {
            var name = run.Name;
            process = 0;
            appEnded = default;
            var status = Prepare(run, out var spawn);
            if (status != Status.Ok)
                return status;
            var manifest = run.Manifest;
            var own = _endpoint.ForSending(run.Badge, out status);
            if (status == Status.Ok)
                status = Give(spawn, own);
            if (status == Status.Ok)
            {
                status = _names.NewIdentity(out var identity);
                if (status == Status.Ok)
                    status = Give(spawn, identity);
            }
            for (var i = 0; status == Status.Ok && i < run.Lent.Length; i++)
            {
                // Not one that was taken away or never asked for.
                var lent = Lend(run, i, out var copy);
                if (lent is not (Status.Ok or Status.NotFound or Status.MissingRights))
                    status = lent;
                if (status == Status.Ok)
                    status = Give(spawn, copy);
            }

            if (status == Status.Ok)
                appEnded = Notification.Create(out status);
            if (status == Status.Ok)
            {
                var watched = appEnded.ForSignalling(out status);
                if (status == Status.Ok)
                {
                    beforeItRuns?.Invoke();
                    status = _process.Run(spawn, watched, out process);
                    watched.Close();
                    // What the owner changed before it was in the list did not find it there.
                    if (status == Status.Ok && manifest.Permissions != AppPermissions.None)
                        Check(run);
                }
            }

            if (status != Status.Ok)
            {
                TakeBack(run, 0);
                TakeBack(run, 1);
                _process.Kill(spawn);       // discards the prepared start and what it was given
                if (appEnded.IsValid)
                    appEnded.Close();
                Debug.Print("could not start " + name + ": " + ((ulong)status).ToString());
            }

            return status;
        }

        // An installed app that is started again is by then perhaps another version, with a manifest of its own.
        private Status Prepare(AppRun run, out ulong spawn)
        {
            spawn = 0;
            var program = run.Program;
            run.Program = default;
            if (run.IsInstalled && !program.IsValid)
            {
                var fetched = Fetch(run.Name, out program, out var current);
                if (fetched != Status.Ok)
                    return fetched;
                run.Manifest = current;
            }

            var manifest = run.Manifest;
            if (!run.IsInstalled)
                return _process.Prepare(run.Name, run.Arguments, manifest.MemoryMiB * BytesPerMiB, manifest.Threads, manifest.Capabilities, AppCpuWeight,
                    SubsystemNote.Native, out spawn);
            var status = _process.PrepareInstalled(program, run.Name, run.Arguments, manifest.MemoryMiB * BytesPerMiB, manifest.Threads, manifest.Capabilities,
                AppCpuWeight, SubsystemNote.Native, out spawn);
            if (status != Status.Ok)
                program.Close();                            // a call that failed may have left it here
            return status;
        }

        // Grants Process a copy of `made`, or an empty slot, and closes it.
        private Status Give(ulong spawn, Endpoint made)
        {
            var status = _process.Grant(spawn, new Capability(made.Handle), Rights.Send);
            if (made.IsValid)
                made.Close();
            return status;
        }

        // An app's waiter: Process says it ended; an app that asked to be restarted after a crash is started again (#58);
        // once it ends for good, its exit code goes into the table, then Init is told.
        private void Watch(AppRun run, ulong process, Notification appEnded, int slot, Notification ended)
        {
            ulong code;
            while (true)
            {
                code = WaitForEnd(run, process, appEnded, out var fault);
                s_lock.Enter();
                var files = run.Files;
                run.Files = default;
                run.Life++;
                run.Process = 0;
                var closing = run.Closing;
                run.Closing = default;
                s_lock.Exit();
                if (closing.IsValid)
                    closing.Close();
                _networks.End(run.Network);
                _screens.End(run.Screen);
                var picks = TakePicks(run);
                TakeBack(run, 0);
                TakeBack(run, 1);
                // "Only this time" is over.
                if (run.HasAsked)
                    _grants.End(run.Badge);
                run.HasAsked = false;
                // From a thread of its own: supervision must not wait for a disk.
                if (files.IsValid && Thread.Start(() => EndFiles(files)) == null)
                    EndFiles(files);
                if (picks != 0 && Thread.Start(() => EndPicks(picks)) == null)
                    EndPicks(picks);
                if (_isClosing || run.IsStopped)
                    break;
                var crashed = code == ChildProcess.KilledExitCode || code == RuntimeFailureExitCode;
                // From a thread of its own: supervision must never wait on Log.
                var log = _log;
                if (crashed && log != null)
                    Thread.Start(() => log.CrashReport("app." + run.Name, fault));
                if (!crashed || run.Manifest.Restart != AppRestart.OnCrash)
                {
                    if (crashed)
                        Debug.Print("" + run.Name + " crashed; its manifest does not ask for a restart");
                    break;
                }

                if (!run.Policy.ShouldRestart(Clock.MonotonicNanoseconds, out var delay, out var crashes))
                {
                    Debug.Print("" + run.Name + " crashed " + crashes + " times in a minute; not restarting it");
                    break;
                }

                Debug.Print("" + run.Name + " crashed; restarting it");
                Thread.Sleep(delay);
                if (_isClosing || Start(run, null, out process, out appEnded) != Status.Ok)
                    break;
                s_lock.Enter();
                run.Process = process;
                s_lock.Exit();
            }

            s_lock.Enter();
            _runs.Remove(run);
            _apps.MarkEnded(slot, code);
            s_lock.Exit();
            CloseLogAndConfig(run);
            ended.Signal(EndedBit);
            ended.Close();
        }

        // Waits for Process to say the app ended, then reads how (#60: the fault, for a crash report) and its exit code; the
        // killed code when it cannot.
        private ulong WaitForEnd(AppRun run, ulong process, Notification appEnded, out string fault)
        {
            ulong bits;
            Status status;
            do
            {
                status = appEnded.Wait(LookNanoseconds, out bits);
                if (status != Status.TimedOut || !_screens.IsStopWanted(run.Screen))
                    continue;
                Debug.Print(run.Name + " does not answer, and is stopped");
                run.IsStopped = true;
                _process.Kill(process);
            }
            while (status == Status.TimedOut || (status == Status.Ok && (bits & EndedBit) == 0));
            appEnded.Close();
            fault = "ended";
            if (status == Status.Ok && _process.ExitRecord(process, out var end, out var trap, out var pc, out var address) == Status.Ok)
                fault = Describe(end, trap, pc, address);
            return status != Status.Ok || _process.ExitStatus(process, out var code) != Status.Ok ? ChildProcess.KilledExitCode : code;
        }

        /// <summary>A crash's fault as text: the trap, where, and the address touched.</summary>
        internal static string Describe(byte end, string trap, ulong pc, ulong address) =>
            end == 2 ? trap + " at pc 0x" + Hex(pc) + (address != 0 ? ", address 0x" + Hex(address) : string.Empty)
            : end == 3 ? "killed" : "exited";

        private static string Hex(ulong value)
        {
            var digits = new char[16];
            for (var i = 15; i >= 0; i--, value >>= 4)
                digits[i] = "0123456789abcdef"[(int)(value & 0xF)];
            return new string(digits);
        }

        // The app's Log writer and Config section (#60), each named app.<name>, its section with its manifest's settings.
        private void MintLogAndConfig(AppRun run)
        {
            if (_log != null && _log.Mint("app." + run.Name, 0, out var writer) == Status.Ok)
                run.Writer = writer;
            if (_config != null)
            {
                var status = _config.Section("app." + run.Name, run.Manifest.Text, out var section);
                if (status == Status.Ok)
                    run.Section = section;
                else
                    Debug.Print("no Config section for " + run.Name + ": " + ((ulong)status).ToString());
            }
        }

        // Minted for this app alone (#60), once nobody can ask for them any more.
        private static void CloseLogAndConfig(AppRun run)
        {
            if (run.Writer.IsValid)
                run.Writer.Close();
            if (run.Section.IsValid)
                run.Section.Close();
        }

        private AppRun RunOf(ulong badge)
        {
            for (var i = 0; i < _runs.Count; i++)
            {
                if (_runs[i].Badge == badge)
                    return _runs[i];
            }

            return null;
        }

        // What it takes to start an app again (#58).
        private sealed class AppRun
        {
            public AppRun(string name, string arguments, ulong badge, AppManifest manifest, AppConsole console)
            {
                Console = console;
                Name = name;
                Arguments = arguments;
                Badge = badge;
                Manifest = manifest;
                Network = new NetworkRun(badge, name);
                Screen = new ScreenRun(badge, name);
            }

            public string Name { get; }

            public ScreenRun Screen { get; }

            public string Arguments { get; }

            public ulong Badge { get; }

            public AppManifest Manifest { get; set; }

            /// <summary>From a package (#78), not from the initrd.</summary>
            public bool IsInstalled { get; set; }

            /// <summary>An installed app's archive until it is started for the first time.</summary>
            public MemoryObject Program { get; set; }

            /// <summary>Its Log writer and Config section (#60), minted once and kept across restarts.</summary>
            public Endpoint Writer { get; set; }

            public Endpoint Section { get; set; }

            /// <summary>A session to its directory (#74), kept here once it asked for one, except while <see cref="IsOpening"/>; under the lock, as the next two.</summary>
            public Endpoint Files { get; set; }

            public NetworkRun Network { get; }

            /// <summary>Of whoever started it; null when there is none.</summary>
            public AppConsole Console { get; }

            /// <summary>Time and Console as it has copies of them (#213); under the lock.</summary>
            public Endpoint[] Lent { get; } = new Endpoint[2];

            /// <summary>What Picker calls this run (#186), once it asked for a file; under the lock.</summary>
            public ulong Picks { get; set; }

            /// <summary>The owner may have been asked about it.</summary>
            public bool HasAsked { get; set; }

            /// <summary>A call has taken <see cref="Files"/> and will put it back.</summary>
            public bool IsOpening { get; set; }

            /// <summary>How often it ended, so that a session opened for one that has gone is not kept.</summary>
            public int Life { get; set; }

            /// <summary>Its id in Process while it runs (#79); under the lock, as the next three.</summary>
            public ulong Process { get; set; }

            /// <summary>What to signal when the machine is about to stop, if it asked.</summary>
            public Notification Closing { get; set; }

            public bool IsTold { get; set; }

            public bool IsKilled { get; set; }

            /// <summary>The person had it stopped (#97), so it is not started again.</summary>
            public bool IsStopped { get; set; }

            public RestartPolicy Policy { get; } = new RestartPolicy();
        }
    }
}
