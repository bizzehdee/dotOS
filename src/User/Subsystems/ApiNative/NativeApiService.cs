using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.ApiNative
{
    /// <summary>
    /// <see cref="INativeApi"/> (#49). An app is started from the programs Init handed over, only when its image names the
    /// native subsystem, with two capabilities: its own endpoint to ApiNative, badged with its id, and a Name identity
    /// Name minted for it, both Send only. A thread per app waits for it to end, records its exit code and signals Init.
    /// Every capability a refused call brought is closed.
    /// </summary>
    internal sealed class NativeApiService : INativeApi
    {
        // Each app's quota, carved from ApiNative's.
        private const ulong AppMemoryBytes = 16UL * 1024 * 1024;
        private const ulong AppThreads = 16;
        private const ulong AppCapabilities = 64;
        private const ulong AppCpuWeight = 32;
        private const ulong EndedBit = 1;

        private static Lock s_lock;

        private readonly Endpoint _endpoint;
        private readonly NameServiceProxy _names;
        private readonly AppTable _apps = new AppTable();
        private ProgramArchive _programs;

        /// <param name="endpoint">ApiNative's own endpoint, with Duplicate, Send and Transfer, to badge each app's.</param>
        /// <param name="names">A Name capability whose badge is a delegator, to mint each app's identity.</param>
        public NativeApiService(Endpoint endpoint, NameServiceProxy names)
        {
            _endpoint = endpoint;
            _names = names;
        }

        public Status UsePrograms(MemoryObject programs)
        {
            if (IpcServer.CallerBadge != INativeApi.InitBadge || _programs != null)
            {
                programs.Close();
                return _programs != null ? Status.AlreadyExists : Status.MissingRights;
            }

            _programs = ProgramArchive.Open(programs, out var status);
            return status;
        }

        public Status StartApp(string name, string arguments, Notification ended, out ulong app)
        {
            app = 0;
            if (IpcServer.CallerBadge != INativeApi.InitBadge || _programs == null)
            {
                ended.Close();
                return _programs == null ? Status.InvalidArgument : Status.MissingRights;
            }

            s_lock.Enter();
            var slot = _apps.TryAdd(name, out var badge);
            s_lock.Exit();
            if (slot < 0)
            {
                ended.Close();
                return Status.QuotaExceeded;
            }

            var status = Start(name, arguments, badge, out var child);
            if (status != Status.Ok)
            {
                s_lock.Enter();
                _apps.Remove(slot);
                s_lock.Exit();
                ended.Close();
                return status;
            }

            Thread.Start(() => Watch(child, slot, ended));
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

        public Status WhoAmI(out string name)
        {
            s_lock.Enter();
            var status = _apps.NameOf(IpcServer.CallerBadge, out name);
            s_lock.Exit();
            return status;
        }

        // The app's two capabilities, made here and closed once granted: the app's are children of what stays.
        private Status Start(string name, string arguments, ulong badge, out ChildProcess child)
        {
            child = null;
            var own = _endpoint.ForSending(badge, out var status);
            if (status != Status.Ok)
                return status;
            status = _names.NewIdentity(out var identity);
            if (status == Status.Ok)
            {
                var options = new ProgramOptions
                {
                    Arguments = arguments,
                    RequiredSubsystem = SubsystemNote.Native,
                    MemoryBytes = AppMemoryBytes,
                    Threads = AppThreads,
                    Capabilities = AppCapabilities,
                    CpuWeight = AppCpuWeight,
                };
                options.Grant(own, Rights.Send);
                options.Grant(identity, Rights.Send);
                status = _programs.Start(name, options, out child, out var reason);
                if (status != Status.Ok)
                    Debug.Print("api-native: could not start " + name + ": " + reason);
                identity.Close();
            }

            own.Close();
            return status;
        }

        // An app's waiter: its exit code into the table, then Init is told.
        private void Watch(ChildProcess child, int slot, Notification ended)
        {
            var code = child.Wait(out var exit) == Status.Ok ? exit : ChildProcess.KilledExitCode;
            s_lock.Enter();
            _apps.MarkEnded(slot, code);
            s_lock.Exit();
            ended.Signal(EndedBit);
            ended.Close();
        }
    }
}
