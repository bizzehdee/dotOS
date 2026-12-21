using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.ApiNative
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
        private const ulong RuntimeFailureExitCode = 255;

        private static Lock s_lock;

        private readonly Endpoint _endpoint;
        private readonly NameServiceProxy _names;
        private readonly ProcessServiceProxy _process;
        private readonly AppTable _apps = new AppTable();
        private readonly Endpoint[] _services = new Endpoint[3];       // Time, Console, Input (#59)

        /// <param name="endpoint">ApiNative's own endpoint, with Duplicate, Send and Transfer, to badge each app's.</param>
        /// <param name="names">A Name capability whose badge is a delegator, to mint each app's identity.</param>
        /// <param name="process">A Process capability, to start apps through.</param>
        public NativeApiService(Endpoint endpoint, NameServiceProxy names, ProcessServiceProxy process)
        {
            _endpoint = endpoint;
            _names = names;
            _process = process;
        }

        public Status StartApp(string name, string arguments, Notification ended, out ulong app)
        {
            app = 0;
            if (IpcServer.CallerBadge != INativeApi.InitBadge)
            {
                ended.Close();
                return Status.MissingRights;
            }

            // The manifest says what the app may hold; the policy bounds it (#59). Process checks it was signed with the app.
            var manifest = AppManifest.Default;
            var found = _process.Manifest(name, out var text);
            if (found == Status.Ok && !AppManifest.TryParse(text, out manifest, out var problem))
            {
                Debug.Print("api-native: " + name + "'s manifest is refused: " + problem);
                ended.Close();
                return Status.InvalidArgument;
            }

            var refusal = AppPolicy.Refusal(manifest);
            if (refusal != null)
            {
                Debug.Print("api-native: " + name + " is refused by policy: " + refusal);
                ended.Close();
                return Status.MissingRights;
            }

            s_lock.Enter();
            var slot = _apps.TryAdd(name, out var badge);
            s_lock.Exit();
            if (slot < 0)
            {
                ended.Close();
                return Status.QuotaExceeded;
            }

            var status = Start(name, arguments, badge, manifest, out var process, out var appEnded);
            if (status != Status.Ok)
            {
                s_lock.Enter();
                _apps.Remove(slot);
                s_lock.Exit();
                ended.Close();
                return status;
            }

            var run = new AppRun(name, arguments, badge, manifest);
            Thread.Start(() => Watch(run, process, appEnded, slot, ended));
            app = badge;
            return Status.Ok;
        }

        public Status AppExitStatus(ulong app, out ulong code)
        {
            code = 0;
            if (IpcServer.CallerBadge != INativeApi.InitBadge)
                return Status.MissingRights;
            s_lock.Enter();
            var status = _apps.TakeExitStatus(app, out code);
            s_lock.Exit();
            return status;
        }

        public Status UseServices(Endpoint time, Endpoint console, Endpoint input)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge || _services[0].IsValid)
            {
                time.Close();
                console.Close();
                input.Close();
                return Status.MissingRights;
            }

            _services[0] = time;
            _services[1] = console;
            _services[2] = input;
            return Status.Ok;
        }

        public Status WhoAmI(out string name)
        {
            s_lock.Enter();
            var status = _apps.NameOf(IpcServer.CallerBadge, out name);
            s_lock.Exit();
            return status;
        }

        // The app's capabilities, made here and moved to Process with the start: the app's are children of what stays. Its
        // ApiNative endpoint and Name identity, then Time, Console and Input, each only if its manifest declares it, or an
        // empty slot (#59). Process signals bit 1 of `appEnded`, made here, when the app ends.
        private Status Start(string name, string arguments, ulong badge, AppManifest manifest, out ulong process, out Notification appEnded)
        {
            process = 0;
            appEnded = default;
            var status = _process.Prepare(name, arguments, manifest.MemoryMiB * BytesPerMiB, manifest.Threads, manifest.Capabilities, AppCpuWeight,
                SubsystemNote.Native, out var spawn);
            if (status != Status.Ok)
                return status;
            var own = _endpoint.ForSending(badge, out status);
            if (status == Status.Ok)
                status = _process.Grant(spawn, new Capability(own.Handle), Rights.Send);
            if (status == Status.Ok)
            {
                status = _names.NewIdentity(out var identity);
                if (status == Status.Ok)
                    status = _process.Grant(spawn, new Capability(identity.Handle), Rights.Send);
            }
            for (var i = 0; status == Status.Ok && i < _services.Length; i++)
            {
                var service = i == 0 ? AppServices.Time : i == 1 ? AppServices.Console : AppServices.Input;
                var copy = default(Endpoint);
                if ((manifest.Services & service) != 0 && _services[i].IsValid)
                    copy = _services[i].Duplicate(Rights.Send | Rights.Transfer, out status);
                if (status == Status.Ok)
                    status = _process.Grant(spawn, new Capability(copy.Handle), Rights.Send);
            }

            if (status == Status.Ok)
                appEnded = Notification.Create(out status);
            if (status == Status.Ok)
            {
                var watched = appEnded.ForSignalling(out status);
                if (status == Status.Ok)
                    status = _process.Run(spawn, watched, out process);
            }

            if (status != Status.Ok)
            {
                _process.Kill(spawn);       // discards the prepared start and what it was given
                if (appEnded.IsValid)
                    appEnded.Close();
                Debug.Print("api-native: could not start " + name + ": " + ((ulong)status).ToString());
            }

            return status;
        }

        // An app's waiter: Process says it ended; an app that asked to be restarted after a crash is started again (#58);
        // once it ends for good, its exit code goes into the table, then Init is told.
        private void Watch(AppRun run, ulong process, Notification appEnded, int slot, Notification ended)
        {
            ulong code;
            while (true)
            {
                code = WaitForEnd(process, appEnded);
                var crashed = code == ChildProcess.KilledExitCode || code == RuntimeFailureExitCode;
                if (!crashed || run.Manifest.Restart != AppRestart.OnCrash)
                {
                    if (crashed)
                        Debug.Print("api-native: " + run.Name + " crashed; its manifest does not ask for a restart");
                    break;
                }

                if (!run.Policy.ShouldRestart(Clock.MonotonicNanoseconds, out var delay, out var crashes))
                {
                    Debug.Print("api-native: " + run.Name + " crashed " + crashes + " times in a minute; not restarting it");
                    break;
                }

                Debug.Print("api-native: " + run.Name + " crashed; restarting it");
                Thread.Sleep(delay);
                if (Start(run.Name, run.Arguments, run.Badge, run.Manifest, out process, out appEnded) != Status.Ok)
                    break;
            }

            s_lock.Enter();
            _apps.MarkEnded(slot, code);
            s_lock.Exit();
            ended.Signal(EndedBit);
            ended.Close();
        }

        // Waits for Process to say the app ended, then reads its exit code; the killed code when it cannot.
        private ulong WaitForEnd(ulong process, Notification appEnded)
        {
            ulong bits;
            Status status;
            do
            {
                status = appEnded.Wait(out bits);
            }
            while (status == Status.Ok && (bits & EndedBit) == 0);
            appEnded.Close();
            return status != Status.Ok || _process.ExitStatus(process, out var code) != Status.Ok ? ChildProcess.KilledExitCode : code;
        }

        // What it takes to start an app again (#58).
        private sealed class AppRun
        {
            public AppRun(string name, string arguments, ulong badge, AppManifest manifest)
            {
                Name = name;
                Arguments = arguments;
                Badge = badge;
                Manifest = manifest;
            }

            public string Name { get; }

            public string Arguments { get; }

            public ulong Badge { get; }

            public AppManifest Manifest { get; }

            public RestartPolicy Policy { get; } = new RestartPolicy();
        }
    }
}
