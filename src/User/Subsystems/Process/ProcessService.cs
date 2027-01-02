using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.ProcessSubsystem
{
    /// <summary>
    /// <see cref="IProcessService"/> (#56). Each start is an entry owned by its caller's badge: prepared, given its grants,
    /// running (a thread waits for it and signals the caller), then ended until the caller reads how. An id names the
    /// entry's slot and a generation, so an id outlives nothing it named. Every capability a refused call brought is closed.
    /// </summary>
    internal sealed partial class ProcessService : IProcessService
    {
        private const int MaxEntries = 64;
        private const ulong EndedBit = 1;
        private const int MaxManifestBytes = 4096;
        private const int SlotBits = 16;

        private static Lock s_lock;

        private readonly Entry[] _entries = new Entry[MaxEntries];
        private ProgramArchive _programs;
        private AppSignatures _apps;
        private LogProxy _log;
        private ulong _generation;

        public Status UsePrograms(MemoryObject programs)
        {
            if (IpcServer.CallerBadge != IProcessService.InitBadge || _programs != null)
            {
                programs.Close();
                return _programs != null ? Status.AlreadyExists : Status.MissingRights;
            }

            _programs = ProgramArchive.Open(programs, out var status);
            if (_programs != null)
                _apps = AppSignatures.Load(_programs);
            return status;
        }

        public Status CopyPrograms(out MemoryObject programs)
        {
            programs = default;
            if (IpcServer.CallerBadge != IProcessService.InitBadge)
                return Status.MissingRights;
            if (_programs == null)
                return Status.InvalidArgument;
            programs = _programs.CopyArchive(out var status);
            return status;
        }

        public Status Prepare(string name, string arguments, ulong memoryBytes, ulong guaranteedBytes, ulong threads, ulong capabilities, ulong cpuWeight,
            string requiredSubsystem, out ulong spawn) =>
            Prepare(_programs, isInstalled: false, name, arguments, memoryBytes, guaranteedBytes, threads, capabilities, cpuWeight, requiredSubsystem, out spawn);

        public Status PrepareInstalled(MemoryObject program, string name, string arguments, ulong memoryBytes, ulong guaranteedBytes, ulong threads, ulong capabilities, ulong cpuWeight,
            string requiredSubsystem, out ulong spawn)
        {
            spawn = 0;
            if (IpcServer.CallerBadge != IProcessService.ApiNativeBadge && IpcServer.CallerBadge != IProcessService.DeviceBadge)
            {
                program.Close();
                return Status.MissingRights;
            }

            // What is verified has to be what is loaded, so nobody else may have it in their hands meanwhile.
            var theirs = ProgramArchive.Open(program, out var status);
            if (theirs == null)
            {
                program.Close();
                return status;
            }

            var copy = theirs.CopyArchive(out status);
            theirs.Close();
            if (status != Status.Ok)
                return status;
            var own = ProgramArchive.Open(copy, out status);
            if (own == null)
            {
                copy.Close();
                return status;
            }

            status = Prepare(own, isInstalled: true, name, arguments, memoryBytes, guaranteedBytes, threads, capabilities, cpuWeight, requiredSubsystem, out spawn);
            if (status != Status.Ok)
                own.Close();
            return status;
        }

        // An installed app's archive goes with its entry; the initrd stays.
        private Status Prepare(ProgramArchive programs, bool isInstalled, string name, string arguments, ulong memoryBytes, ulong guaranteedBytes, ulong threads, ulong capabilities,
            ulong cpuWeight, string requiredSubsystem, out ulong spawn)
        {
            spawn = 0;
            var owner = IpcServer.CallerBadge;
            if (owner == 0 || owner == IProcessService.DebugBadge)
                return Status.MissingRights;
            if (guaranteedBytes != 0 && owner != IProcessService.InitBadge && owner != IProcessService.DeviceBadge)
                return Status.MissingRights;
            if (programs == null)
                return Status.InvalidArgument;
            if (!programs.Contains(name))
                return Status.NotFound;
            if (arguments.Length > ProgramOptions.MaxArgumentsLength)
                return Status.InvalidArgument;
            // An app runs only as it was signed, with the manifest it was signed with (#59).
            if (owner == IProcessService.ApiNativeBadge)
            {
                var refusal = _apps == null ? "no trusted key in the initrd" : _apps.Failure(programs, name);
                if (refusal != null)
                {
                    Debug.Print("refused to start " + name + ": " + refusal);
                    _log?.Audit("refused to start app " + name + ": " + refusal);
                    return Status.MissingRights;
                }
            }

            var options = new ProgramOptions
            {
                Arguments = arguments,
                RequiredSubsystem = requiredSubsystem.Length == 0 ? null : requiredSubsystem,
                MemoryGuaranteed = guaranteedBytes,
                MemoryHeadroom = guaranteedBytes == 0 ? IProcessService.Headroom : 0,
            };
            if (memoryBytes != 0)
                options.MemoryBytes = memoryBytes;
            if (threads != 0)
                options.Threads = threads;
            if (capabilities != 0)
                options.Capabilities = capabilities;
            if (cpuWeight != 0)
                options.CpuWeight = cpuWeight;

            s_lock.Enter();
            var slot = FreeSlot();
            if (slot >= 0)
            {
                _generation++;
                var id = (_generation << SlotBits) | (uint)(slot + 1);
                _entries[slot] = new Entry(owner, id, name, options, programs, isInstalled);
                spawn = id;
            }

            s_lock.Exit();
            return slot < 0 ? Status.QuotaExceeded : Status.Ok;
        }

        public Status Grant(ulong spawn, Capability capability, Rights rights)
        {
            s_lock.Enter();
            var entry = Find(spawn);
            // An empty capability keeps its slot empty (#59).
            var empty = !capability.IsValid;
            var status = entry == null || entry.Child != null ? Status.InvalidArgument
                : !(empty ? entry.Options.GrantEmpty() : entry.Options.Grant(capability, rights)) ? Status.QuotaExceeded
                : Status.Ok;
            if (status == Status.Ok && !empty)
                entry.Hold(capability);
            s_lock.Exit();
            if (status != Status.Ok)
                capability.Close();
            return status;
        }

        public Status Run(ulong spawn, Notification ended, out ulong process)
        {
            process = 0;
            s_lock.Enter();
            var entry = Find(spawn);
            var taken = entry != null && entry.Child == null && !entry.Starting;
            if (taken)
                entry.Starting = true;
            s_lock.Exit();
            if (!taken)
            {
                ended.Close();
                return Status.InvalidArgument;
            }

            // The loader gives the child its own copies of the grants; Process's go either way.
            var status = entry.Programs.Start(entry.Name, entry.Options, out var child, out var reason);
            entry.CloseHeld();
            if (status != Status.Ok)
            {
                Debug.Print("could not start " + entry.Name + ": " + reason);
                s_lock.Enter();
                Free(entry);
                s_lock.Exit();
                ended.Close();
                return status;
            }

            s_lock.Enter();
            entry.Child = child;
            entry.Ended = ended;
            var isAbandoned = entry.IsAbandoned || entry.IsUnwanted;
            s_lock.Exit();
            Thread.Start(() => Watch(entry));
            if (isAbandoned)
                child.Kill();           // its owner died while it was being started, and EndAllOf had nothing to end yet
            process = entry.Id;
            return Status.Ok;
        }

        public Status ExitStatus(ulong process, out ulong code)
        {
            code = 0;
            s_lock.Enter();
            var entry = Find(process);
            var status = entry == null || entry.Child == null ? Status.InvalidArgument
                : !entry.Done ? Status.WouldBlock
                : Status.Ok;
            if (status == Status.Ok)
            {
                code = entry.Code;
                Free(entry);
            }

            s_lock.Exit();
            return status;
        }

        /// <summary>Ends a running program, or discards a prepared start and the capabilities granted to it.</summary>
        public Status Kill(ulong process)
        {
            s_lock.Enter();
            var entry = Find(process);
            var child = entry?.Child;
            var discard = entry != null && child == null && !entry.Starting;
            if (discard)
                Free(entry);
            s_lock.Exit();
            if (discard)
            {
                entry.CloseHeld();
                return Status.Ok;
            }

            return child == null ? Status.InvalidArgument : child.Kill();
        }

        public Status EndAllOf(ulong owner, out uint ended)
        {
            ended = 0;
            if (IpcServer.CallerBadge != IProcessService.InitBadge)
                return Status.MissingRights;
            var children = new ChildProcess[MaxEntries];
            var neverRun = new Entry[MaxEntries];
            var count = 0;
            var neverRunCount = 0;
            s_lock.Enter();
            for (var i = 0; i < MaxEntries; i++)
            {
                var entry = _entries[i];
                if (entry == null || (entry.Owner != owner && !(owner == IProcessService.DebugBadge && (entry.Debugged || entry.Options.IsHeld))))
                    continue;
                // Still being started for a debugger that is gone.
                entry.IsUnwanted |= entry.Options.IsHeld && entry.Child == null;
                if (entry.Child != null && !entry.Done)
                    children[count++] = entry.Child;
                if (entry.Owner != owner)
                    continue;
                // Nobody will ask how it ended (#168), so its place is free now, or once it has ended.
                entry.IsAbandoned = true;
                if (entry.Child == null && !entry.Starting)
                    neverRun[neverRunCount++] = entry;
                if (entry.Done || (entry.Child == null && !entry.Starting))
                    _entries[i] = null;
            }

            s_lock.Exit();
            for (var i = 0; i < neverRunCount; i++)
                neverRun[i].CloseHeld();
            for (var i = 0; i < count; i++)
            {
                if (children[i].Kill() == Status.Ok)
                    ended++;
            }

            return Status.Ok;
        }

        public Status UseLog(Endpoint writer)
        {
            if (IpcServer.CallerBadge != IProcessService.InitBadge || _log != null)
            {
                writer.Close();
                return Status.MissingRights;
            }

            _log = new LogProxy(writer);
            return Status.Ok;
        }

        public Status ExitRecord(ulong process, out byte end, out string trap, out ulong pc, out ulong address)
        {
            end = 0;
            trap = string.Empty;
            pc = address = 0;
            s_lock.Enter();
            var entry = Find(process);
            var child = entry != null && entry.Done ? entry.Child : null;
            s_lock.Exit();
            if (child == null)
                return entry == null ? Status.InvalidArgument : Status.WouldBlock;
            end = child.EndKind;
            trap = child.TrapName;
            pc = child.FaultPc;
            address = child.FaultAddress;
            return Status.Ok;
        }

        public Status Manifest(string name, out string text)
        {
            text = string.Empty;
            if (IpcServer.CallerBadge == 0)
                return Status.MissingRights;
            if (_programs == null)
                return Status.InvalidArgument;
            var member = name + ".manifest";
            if (!_programs.Contains(member))
                return Status.NotFound;
            var bytes = _programs.Read(member, MaxManifestBytes);
            if (bytes == null)
                return Status.InvalidArgument;
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
                chars[i] = bytes[i] < 0x80 ? (char)bytes[i] : '?';
            text = new string(chars);
            return Status.Ok;
        }

        // A thread per started program: its end is recorded, then the caller's notification signalled and given back.
        private void Watch(Entry entry)
        {
            var status = entry.Child.Wait(out var code);
            s_lock.Enter();
            entry.Code = status == Status.Ok ? code : ChildProcess.KilledExitCode;
            entry.Done = true;
            var ended = entry.Ended;
            if (entry.IsAbandoned)
                Free(entry);
            s_lock.Exit();
            ended.Signal(EndedBit);
            ended.Close();
        }

        // Under the lock: the entry `id` names, if the caller owns it.
        private Entry Find(ulong id)
        {
            var slot = (long)(id & ((1UL << SlotBits) - 1)) - 1;
            if (slot < 0 || slot >= MaxEntries)
                return null;
            var entry = _entries[slot];
            return entry != null && entry.Id == id && entry.Owner == IpcServer.CallerBadge ? entry : null;
        }

        private int FreeSlot()
        {
            for (var i = 0; i < MaxEntries; i++)
            {
                if (_entries[i] == null)
                    return i;
            }

            return -1;
        }

        private void Free(Entry entry)
        {
            for (var i = 0; i < MaxEntries; i++)
            {
                if (_entries[i] == entry)
                    _entries[i] = null;
            }
        }

        private sealed class Entry
        {
            private readonly Capability[] _held = new Capability[ProgramOptions.MaxGrants];
            private int _heldCount;

            private readonly bool _isInstalled;

            public Entry(ulong owner, ulong id, string name, ProgramOptions options, ProgramArchive programs, bool isInstalled)
            {
                Programs = programs;
                _isInstalled = isInstalled;
                Owner = owner;
                Id = id;
                Name = name;
                Options = options;
            }

            public ulong Owner { get; }

            public ulong Id { get; }

            public string Name { get; }

            public ProgramOptions Options { get; }

            /// <summary>Where the program is; an installed app's own archive (#78) is closed by <see cref="CloseHeld"/>.</summary>
            public ProgramArchive Programs { get; }

            public bool Starting { get; set; }

            public ChildProcess Child { get; set; }

            public Notification Ended { get; set; }

            public bool Done { get; set; }

            /// <summary>Its owner died (<see cref="EndAllOf"/>): nobody will ask how it ended.</summary>
            public bool IsAbandoned { get; set; }

            /// <summary>It is to end as soon as it has started (#204).</summary>
            public bool IsUnwanted { get; set; }

            /// <summary>The Debug subsystem has it open (#61).</summary>
            public bool Debugged { get; set; }

            public ulong Code { get; set; }

            public void Hold(Capability capability) => _held[_heldCount++] = capability;

            public void CloseHeld()
            {
                for (var i = 0; i < _heldCount; i++)
                    _held[i].Close();
                _heldCount = 0;
                if (_isInstalled)
                    Programs.Close();
            }
        }
    }
}
