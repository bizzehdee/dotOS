using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Processes
{
    /// <summary>
    /// A program <see cref="ProgramArchive.Start"/> started (#48). It holds the child's process and thread capabilities,
    /// the notification the kernel signals when the child ends, and the memory objects its image, stack and TLS live in:
    /// those stay with the creator, since closing one would take its pages from the child, and are closed once the child
    /// has ended.
    /// </summary>
    public sealed class ChildProcess
    {
        /// <summary>The exit status of a child the kernel killed (its <c>ProcessFaults.KilledExitCode</c>).</summary>
        public const ulong KilledExitCode = 0xFFFF_FFFF_FFFF_FFFF;

        internal const ulong EndedBit = 1;

        private readonly ulong[] _memory;
        private readonly int _memoryCount;
        private ulong _process;
        private ulong _thread;
        private ulong _ended;
        private bool _hasEnded;
        private ulong _exitCode;
        private readonly ulong _imageBytes;
        private readonly string _build;

        internal ChildProcess(string name, ulong process, ulong thread, ulong ended, ulong[] memory, int memoryCount, ulong loadAddress, ulong entry, ulong imageBytes, string build)
        {
            Name = name;
            _process = process;
            _thread = thread;
            _ended = ended;
            _memory = memory;
            _memoryCount = memoryCount;
            LoadAddress = loadAddress;
            Entry = entry;
            _imageBytes = imageBytes;
            _build = build;
        }

        /// <summary>The program's name in the archive.</summary>
        public string Name { get; }

        /// <summary>
        /// What was added to every address in its program file (#189). It is random, and worth something to an attacker: for a debugger that has the child open, and
        /// for no log.
        /// </summary>
        public ulong LoadAddress { get; }

        /// <summary>Where its first instruction is (#204), which says as much as <see cref="LoadAddress"/>.</summary>
        public ulong Entry { get; }

        /// <summary>
        /// Ends the child as a fault would (#56): <see cref="Wait"/> then gives <see cref="KilledExitCode"/>. Nothing once it
        /// has ended and been waited for.
        /// </summary>
        public Status Kill() => _hasEnded ? Status.Ok : Syscalls.ProcessKill(_process);

        /// <summary>
        /// A capability to the child for a debugger (#61): Manage, and Transfer to hand it over. The caller decides who may
        /// have one. Once the child has ended there is none.
        /// </summary>
        public Capability ForDebugging(out Status status)
        {
            var handle = 0UL;
            status = _hasEnded ? Status.PeerDied : Syscalls.CapDuplicate(_process, Rights.Manage | Rights.Transfer, 0, out handle);
            return new Capability(status == Status.Ok ? handle : 0);
        }

        /// <summary>Its quota, with what it uses and the most that it used (#215); <see cref="Status.PeerDied"/> once it has ended.</summary>
        public unsafe Status Quota(out QuotaInfo quota)
        {
            QuotaInfo info = default;
            var status = _hasEnded ? Status.PeerDied : Syscalls.QuotaGet(_process, &info);
            quota = info;
            return status;
        }

        /// <summary>
        /// Waits until the child has ended, then gives back everything it held for it. <paramref name="exitCode"/> is its
        /// main thread's exit code, or <see cref="KilledExitCode"/> when the kernel killed it. Later calls return the same.
        /// </summary>
        public Status Wait(out ulong exitCode)
        {
            exitCode = _exitCode;
            if (_hasEnded)
                return Status.Ok;
            while (true)
            {
                var status = Syscalls.NotifyWait(_ended, 0, out var bits);
                if (status != Status.Ok)
                    return status;
                if ((bits & EndedBit) != 0)
                    break;
            }

            var read = Syscalls.ProcessExitStatus(_process, out _exitCode);
            if (read != Status.Ok)
                return read;
            ReadRecord();
            _hasEnded = true;
            exitCode = _exitCode;
            Release();
            return Status.Ok;
        }

        /// <summary>How it ended (#60), once <see cref="Wait"/> has returned: 1 exited, 2 a fault killed it, 3 killed; 0 before.</summary>
        public byte EndKind { get; private set; }

        /// <summary>The same for a crash report (#60), as <see cref="ProgramFault.Describe"/> says it, without <see cref="LoadAddress"/>; "ended" before.</summary>
        public string Fault { get; private set; } = "ended";

        // The kernel's exit record (#60), read while the process capability is still held.
        private unsafe void ReadRecord()
        {
            ExitRecordInfo info;
            if (Syscalls.ProcessExitRecord(_process, &info) != Status.Ok)
                return;
            EndKind = (byte)info.End;
            var length = 0;
            while (length < ExitRecordInfo.NameBytes && info.Name[length] != 0)
                length++;
            var chars = new char[length];
            for (var i = 0; i < length; i++)
                chars[i] = (char)info.Name[i];
            Fault = ProgramFault.Describe(EndKind, new string(chars), info.ProgramCounter, info.HasAddress != 0 ? info.Address : null, LoadAddress, _imageBytes, _build);
        }

        // Its memory objects, which a living child would lose its pages with; then the capabilities to it.
        private void Release()
        {
            for (var i = 0; i < _memoryCount; i++)
                Syscalls.CapClose(_memory[i]);
            Syscalls.CapClose(_thread);
            Syscalls.CapClose(_process);
            Syscalls.CapClose(_ended);
            _thread = 0;
            _process = 0;
            _ended = 0;
        }
    }
}
