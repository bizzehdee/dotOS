#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block.Nvme
{
    /// <summary>
    /// An NVMe controller (#70; NVMe 1.4) with the admin queue and one pair of I/O queues, which its namespaces share, one command
    /// at a time. A command that never ends, or a completion that makes no sense, has the controller reset and set up again: only
    /// then is the memory it was given the driver's again. Namespaces can come, go and change (#72): the controller's event is looked for
    /// each second and before every request, so that none reaches a namespace that took another's place.
    /// </summary>
    internal sealed class NvmeController : IDiskController
    {
        public const int PageBytes = 4096;

        // Registers (§3.1).
        private const int NameAt = 4;                   // serial number and model (figure 247)
        private const int NameBytes = 60;
        private const ulong CapabilitiesAt = 0x00;
        private const ulong ConfigurationAt = 0x14;
        private const ulong StatusAt = 0x1C;
        private const ulong AdminSizesAt = 0x24;
        private const ulong AdminSubmissionAt = 0x28;
        private const ulong AdminCompletionAt = 0x30;
        private const ulong DoorbellsAt = 0x1000;

        private const uint Enable = 1;
        private const uint NormalShutdown = 1 << 14;
        private const uint ShutdownMask = 3 << 14;
        private const uint EntrySizes = 6 << 16 | 4 << 20;      // 64-byte commands, 16-byte completions
        private const uint Ready = 1;
        private const uint Fatal = 1 << 1;
        private const uint ShutdownStatusMask = 3 << 2;
        private const uint ShutdownDone = 2 << 2;

        private const byte CreateSubmissionQueue = 0x01;
        private const byte CreateCompletionQueue = 0x05;
        private const byte GetLogPage = 0x02;
        private const byte Identify = 0x06;
        private const byte AsynchronousEvent = 0x0C;
        private const byte SetFeatures = 0x09;
        private const uint NumberOfQueues = 7;
        private const uint PowerTransitions = 0x0C;

        // Events (§5.2, §5.14.1.4, §5.21.1.11): the same bit says that it can report changed namespaces, and that it is to.
        private const uint EventConfiguration = 0x0B;
        private const uint NamespaceNotices = 1 << 8;
        private const uint EventKindMask = 0xFF07;              // its type, and what it is about
        private const uint NamespacesChanged = 2;               // a notice, the first
        private const uint ChangedNamespaces = 4 | (PageBytes / 4 - 1) << 16;
        private const uint AllNamespaces = uint.MaxValue;
        private const int LookMilliseconds = 1_000;
        private const int MostIdleLooks = 30;           // it starts anew each time, which wears it and takes a while

        private const uint IdentifyNamespace = 0;
        private const uint IdentifyController = 1;
        private const uint IdentifyActive = 2;
        private const byte FlushCommand = 0x00;
        private const byte WriteCommand = 0x01;
        private const byte ReadCommand = 0x02;

        private const int QueueSize = 16;
        private const int DataBytes = 128 * 1024;
        private const int MaxNamespaces = 16;
        private const int TimeoutUnitMilliseconds = 500;
        private const int AdminMilliseconds = 10_000;

        // Together less than Device waits for a driver to let a device go.
        private const int ShutdownMilliseconds = 5_000;
        private const int DisableMilliseconds = 2_000;

        private readonly RegisterBlock _registers;
        private readonly CompletionWait _wait;
        private readonly CompletionWait _watch = new CompletionWait(null);     // the interrupt is for whoever has a request
        private readonly bool _interrupts;
        private readonly Action? _wasReset;
        private readonly Action<bool>? _setPower;
        private readonly DmaBuffer _list;               // the addresses of the data's pages after the first
        private readonly DmaBuffer _info;               // what admin commands answer: Data can hold a request's blocks
        private readonly NvmeQueue _admin;
        private readonly NvmeQueue _io;
        private readonly int _readyMilliseconds;
        private readonly Func<bool> _adminDone;
        private readonly Func<bool> _ioDone;
        private readonly NvmeDisk?[] _disks = new NvmeDisk?[MaxNamespaces];
        private readonly List<IDisk> _gone = new List<IDisk>();
        private readonly List<IDisk> _found = new List<IDisk>();
        private uint _spaces;
        private byte[]? _powerStates;                   // when it is to go into which
        private byte[] _name = new byte[NameBytes];
        private bool _hasEvents;
        private bool _mustLook;                         // it was reset, and what it would have reported is lost
        private NvmeDisk? _current;                     // whose request the I/O queue has
        private bool _isComplete;
        private bool _isDead;
        private bool _isOff;
        private bool _hasBeenOff;
        private int _idleLooks;                         // since the last request
        private bool _isAbandoned;                      // a request was given up while the controller still had it

        private NvmeController(RegisterBlock registers, CompletionWait wait, bool interrupts, DmaBuffer[] memory, int size, ulong stride, int readyMilliseconds,
            Action? wasReset, Action<bool>? setPower)
        {
            _wasReset = wasReset;
            _setPower = setPower;
            _registers = registers;
            _wait = wait;
            _interrupts = interrupts;
            _admin = new NvmeQueue(memory[0], memory[1], registers, DoorbellsAt, DoorbellsAt + stride, size);
            _io = new NvmeQueue(memory[2], memory[3], registers, DoorbellsAt + 2 * stride, DoorbellsAt + 3 * stride, size);
            _list = memory[4];
            Data = memory[5];
            _info = memory[6];
            for (var page = 1; page < DataBytes / PageBytes; page++)
                _list.Write64((page - 1) * 8, Data.PhysicalAddress + (ulong)(page * PageBytes));
            _list.SyncForDevice();
            _readyMilliseconds = readyMilliseconds;
            _adminDone = () => _isComplete = _admin.TryComplete();
            _ioDone = () => (_isComplete = _io.TryComplete()) || _current!.IsCancelled;
        }

        public DmaBuffer Data { get; }

        /// <summary>How long nobody looks at it when nothing is asked of it; tests have less patience.</summary>
        public int IdleMilliseconds { get; set; } = LookMilliseconds;

        public Gate Gate { get; } = new Gate();

        /// <summary>The most bytes one command moves.</summary>
        public uint MaxBytes { get; private set; } = DataBytes;

        public bool HasVolatileCache { get; private set; }

        /// <summary>
        /// Checks what the controller can do, without waiting for it. <see cref="Status.NotImplemented"/> when it lacks the NVM
        /// commands or 4 KiB pages. <paramref name="wasReset"/> is called each time it has given up all memory it had: only then may it use any.
        /// </summary>
        /// <param name="setPower">Turns the whole device off and on again, for a controller that cannot save power by itself; null when that cannot be done.</param>
        public static Status Open(RegisterBlock registers, Func<int, DmaBuffer?> allocate, CompletionWait wait, bool interrupts, out NvmeController? controller,
            Action? wasReset = null, Action<bool>? setPower = null)
        {
            controller = null;
            if (registers.Length < DoorbellsAt)
                return Status.InvalidArgument;
            var low = registers.Read32(CapabilitiesAt);
            var high = registers.Read32(CapabilitiesAt + 4);
            var stride = 4UL << (int)(high & 0xF);
            var hasNvm = (high >> 5 & 1) != 0;
            var leastPage = high >> 16 & 0xF;
            var entries = (int)(low & 0xFFFF) + 1;
            if (low == uint.MaxValue || !hasNvm || leastPage != 0 || entries < 2)
                return Status.NotImplemented;
            if (registers.Length < DoorbellsAt + 4 * stride)
                return Status.InvalidArgument;
            var size = entries < QueueSize ? entries : QueueSize;
            var memory = new DmaBuffer[7];
            for (var i = 0; i < memory.Length; i++)
            {
                var bytes = i == 5 ? DataBytes : i is 4 or 6 ? PageBytes : i % 2 == 0 ? NvmeQueue.SubmissionBytes(size) : NvmeQueue.CompletionQueueBytes(size);
                var allocated = allocate(bytes);
                if (allocated == null)
                    return Status.QuotaExceeded;
                memory[i] = allocated;
            }

            var units = (int)(low >> 24);
            controller = new NvmeController(registers, wait, interrupts, memory, size, stride, (units == 0 ? 1 : units) * TimeoutUnitMilliseconds, wasReset, setPower);
            return Status.Ok;
        }

        public Status FindDisks(List<IDisk> disks)
        {
            Gate.Enter();
            var status = Find(disks);
            Gate.Exit();
            return status;
        }

        public Status WaitForChanges(List<IDisk> gone, List<IDisk> found)
        {
            while (!_wait.IsCancelled)
            {
                Gate.Enter();
                // One that is off says nothing, and is looked at when it is on again.
                var isWatched = _hasEvents || _isOff || MayTurnOff;
                if (_hasEvents && !_isOff)
                    Refresh();
                // Those that went first: another can have the same number.
                var ready = _gone.Count != 0 ? _gone : _found;
                foreach (var disk in ready)
                    (ready == _gone ? gone : found).Add(disk);
                ready.Clear();
                if (gone.Count + found.Count == 0 && !_isOff && MayTurnOff && ++_idleLooks > MostIdleLooks)
                    TurnOff();
                Gate.Exit();
                if (gone.Count + found.Count != 0)
                    return Status.Ok;
                if (!isWatched)
                    return Status.NotImplemented;
                _watch.Idle(IdleMilliseconds);
            }

            return Status.DeviceRemoved;
        }

        /// <summary>None: what comes out is the whole controller.</summary>
        public int SlotOf(IDisk disk) => -1;

        public void PowerOff(IDisk disk)
        {
        }

        public void Cancel()
        {
            _wait.Cancel();
            _watch.Cancel();
        }

        public void Suspend()
        {
            Gate.Enter();
            ShutDown();
        }

        public void Resume()
        {
            Return();
            Gate.Exit();
        }

        // Only where it would otherwise save none.
        private bool MayTurnOff => _setPower != null && _powerStates == null && !_isDead && !_wait.IsCancelled;

        private void TurnOff()
        {
            ShutDown();
            _setPower!(false);
            _isOff = true;
            if (!_hasBeenOff)
                Debug.Print("the controller is turned off while nothing uses it");
            _hasBeenOff = true;
        }

        private void TurnOn()
        {
            _setPower!(true);
            _isOff = false;
        }

        // After it was without power, or as good as.
        private void Return()
        {
            var status = BringUp();
            if (status == Status.Ok)
                status = Ask(IdentifyController, 0);
            // Of the same controller a namespace is known by its number and size; of another one, only by its own identifier.
            if (status == Status.Ok)
                status = Look(_info.Span.Slice(NameAt, NameBytes).SequenceEqual(_name) ? new uint[0] : new[] { AllNamespaces });
            if (status != Status.Ok)
            {
                _isDead = true;
                Debug.Print("the controller did not come back: " + ((ulong)status).ToString());
            }
        }

        /// <summary>Tells it that it will lose power, so it writes its cache out, then stops it (§7.6.2).</summary>
        public void Stop(bool surprise)
        {
            if (surprise)
                return;
            Gate.Enter();
            ShutDown();
            Gate.Exit();
        }

        private void ShutDown()
        {
            if (_isOff)
                TurnOn();
            var configuration = _registers.Read32(ConfigurationAt);
            if ((configuration & Enable) != 0 && (_registers.Read32(StatusAt) & Ready) != 0)
            {
                _registers.Write32(ConfigurationAt, configuration & ~ShutdownMask | NormalShutdown);
                CompletionWait.PollStopping(() => (_registers.Read32(StatusAt) & ShutdownStatusMask) == ShutdownDone, ShutdownMilliseconds);
            }

            _registers.Write32(ConfigurationAt, 0);
            CompletionWait.PollStopping(() => (_registers.Read32(StatusAt) & Ready) == 0, DisableMilliseconds);
        }

        /// <summary>Under <see cref="Gate"/>: moves <paramref name="bytes"/> of <see cref="Data"/>.</summary>
        public Status Transfer(NvmeDisk disk, ulong block, uint count, uint bytes, bool isWrite)
        {
            var looked = Refresh(disk);
            if (looked != Status.Ok)
                return looked;
            _current = disk;
            Data.SyncForDevice(0, (int)bytes);
            var status = Execute(_io, _ioDone, new NvmeCommand
            {
                Opcode = isWrite ? WriteCommand : ReadCommand,
                Namespace = disk.Id,
                Data = Data.PhysicalAddress,
                MoreData = bytes <= PageBytes ? 0 : bytes <= 2 * PageBytes ? Data.PhysicalAddress + PageBytes : _list.PhysicalAddress,
                Dword10 = (uint)block,
                Dword11 = (uint)(block >> 32),
                Dword12 = count - 1,
            }, DiskLimits.RequestMilliseconds);
            if (status == Status.Ok && !isWrite)
                Data.SyncForCpu(0, (int)bytes);
            return status;
        }

        /// <summary>Under <see cref="Gate"/>.</summary>
        public Status Flush(NvmeDisk disk)
        {
            var looked = Refresh(disk);
            if (looked != Status.Ok)
                return looked;
            _current = disk;
            return !HasVolatileCache ? Status.Ok : Execute(_io, _ioDone, new NvmeCommand { Opcode = FlushCommand, Namespace = disk.Id }, DiskLimits.FlushMilliseconds);
        }

        private Status Find(List<IDisk> disks)
        {
            var status = BringUp();
            if (status == Status.Ok)
                status = Ask(IdentifyController, 0);
            if (status != Status.Ok)
                return status;
            var data = _info.Span;
            var most = data[77];                        // as a power of 2, in pages; 0 for no limit
            if (most != 0 && most < 5)
                MaxBytes = (uint)PageBytes << most;
            HasVolatileCache = (data[525] & 1) != 0;
            _name = data.Slice(NameAt, NameBytes).ToArray();
            _spaces = _info.Read32(516);
            _powerStates = NvmePowerStates.Plan(data.Slice(0, PageBytes), out var used);
            // Two commands at once, with a place to spare in the queue.
            _hasEvents = (_info.Read32(92) & NamespaceNotices) != 0 && _admin.Size > 2;
            if (_hasEvents)
                Listen(isNew: true);
            // Last of these: it writes over what the controller said.
            if (_powerStates != null && SavePower())
                Debug.Print("the controller saves power by itself in " + used + (used == 1 ? " state" : " states"));
            status = _isDead ? BringUp() : Status.Ok;
            if (status != Status.Ok)
                return status;
            status = Look(new uint[0]);
            foreach (var disk in _found)
                disks.Add(disk);
            _found.Clear();
            return status;
        }

        // Under the gate, before a request for `disk` too: does what the controller asks for since the last time.
        private Status Refresh(NvmeDisk? disk = null)
        {
            _idleLooks = disk != null ? 0 : _idleLooks;
            if (_isOff)
            {
                TurnOn();
                Return();
            }

            _admin.CollectEvent();
            if (_isAbandoned || (_admin.IsBroken && !_isDead))
                BringUp();
            if (_hasEvents && !_isDead)
            {
                if (!_admin.IsListening && !_mustLook)
                {
                    // Others are only about its health; it reports none of their kind again until their log is read.
                    _mustLook = _admin.EventFailure == 0 && (_admin.Event & EventKindMask) == NamespacesChanged;
                    _hasEvents = _admin.EventFailure == 0;
                    if (!_hasEvents)
                        Debug.Print("the controller reports no events any more");
                    else if (!_mustLook)
                        Listen(isNew: false);
                }

                var status = _mustLook ? LookAgain() : Status.Ok;
                if (status != Status.Ok)
                    return status;
            }

            return disk is { IsGone: true } ? Status.DeviceRemoved : Status.Ok;
        }

        private Status LookAgain()
        {
            // Reading the list allows the next event, so what happens from here on is reported again.
            _info.Span.Slice(0, PageBytes).Clear();
            _info.SyncForDevice();
            var status = Execute(_admin, _adminDone, new NvmeCommand { Opcode = GetLogPage, Namespace = AllNamespaces, Data = _info.PhysicalAddress, Dword10 = ChangedNamespaces },
                AdminMilliseconds);
            if (status != Status.Ok)
                return status;
            _info.SyncForCpu();
            var count = 0;
            while (count < PageBytes / 4 && _info.Read32(count * 4) != 0)
                count++;
            var changed = new uint[count];
            for (var i = 0; i < count; i++)
                changed[i] = _info.Read32(i * 4);
            if (!_admin.IsListening)
                Listen(isNew: false);
            status = Look(changed);
            _mustLook &= status != Status.Ok;
            return status;
        }

        // Has the controller report changed namespaces; a new or reset one must be told that it is to.
        private void Listen(bool isNew)
        {
            if (isNew)
            {
                var status = Execute(_admin, _adminDone, new NvmeCommand { Opcode = SetFeatures, Dword10 = EventConfiguration, Dword11 = NamespaceNotices }, AdminMilliseconds,
                    recover: false);
                _hasEvents = status == Status.Ok;
            }

            if (_hasEvents)
                _admin.Listen(new NvmeCommand { Opcode = AsynchronousEvent });
        }

        // Compares the namespaces there are with those that are served.
        private Status Look(uint[] changed)
        {
            var active = new uint[MaxNamespaces];
            var count = 0;
            var status = Ask(IdentifyActive, 0);
            if (status == Status.Ok)
            {
                for (var i = 0; i < PageBytes / 4 && _info.Read32(i * 4) != 0; i++)
                {
                    if (count == MaxNamespaces)
                    {
                        Debug.Print("the controller has more than " + MaxNamespaces + " namespaces; the rest are left alone");
                        break;
                    }

                    active[count++] = _info.Read32(i * 4);
                }
            }
            else if (IsRefusal(status))
            {
                // Before version 1.1 there was no list, and namespaces were numbered from 1.
                for (uint i = 1; i <= _spaces && count < MaxNamespaces; i++)
                    active[count++] = i;
            }
            else
            {
                return status;
            }

            foreach (var known in _disks)
            {
                if (known != null && !Has(active, known.Id))
                    Drop(known);
            }

            for (var i = 0; i < count; i++)
            {
                status = Ask(IdentifyNamespace, active[i]);
                if (status != Status.Ok && !IsRefusal(status))
                    return status;
                NvmeDisk? disk = null;
                if (status != Status.Ok || !NvmeDisk.TryRead(this, active[i], _info, out disk))
                    Debug.Print("namespace " + active[i] + " has a format this does not drive");
                NvmeDisk? known = null;
                foreach (var candidate in _disks)
                    known = candidate != null && candidate.Id == active[i] ? candidate : known;
                // The list holds 1,024; with more, it says only that they are more.
                if (known != null && disk != null && known.IsStill(disk, Has(changed, active[i]) || Has(changed, AllNamespaces)))
                    continue;
                if (known != null)
                    Drop(known);
                if (disk == null)
                    continue;
                for (var place = 0; place < MaxNamespaces; place++)
                {
                    if (_disks[place] != null)
                        continue;
                    _disks[place] = disk;
                    _found.Add(disk);
                    break;
                }
            }

            return Status.Ok;
        }

        // The controller answered the last admin command, with an error; not that it failed itself and was reset.
        private bool IsRefusal(Status status) => status == Status.DeviceError && !_isDead && _admin.Failure != 0;

        private void Drop(NvmeDisk disk)
        {
            disk.IsGone = true;
            for (var i = 0; i < MaxNamespaces; i++)
                _disks[i] = _disks[i] == disk ? null : _disks[i];
            // One that was found and not reported yet needs no removal.
            if (!_found.Remove(disk))
                _gone.Add(disk);
        }

        private static bool Has(uint[] list, uint space)
        {
            foreach (var one in list)
            {
                if (one == space)
                    return true;
            }

            return false;
        }

        // Resets the controller and makes its queues (§7.6.1).
        private Status BringUp()
        {
            _isDead = true;
            _isAbandoned = false;
            var status = Disable();
            if (status != Status.Ok)
                return status;
            _wasReset?.Invoke();
            _admin.Reset();
            _io.Reset();
            _registers.Write32(AdminSizesAt, (uint)(_admin.Size - 1) << 16 | (uint)(_admin.Size - 1));
            WriteAddress(AdminSubmissionAt, _admin.SubmissionAddress);
            WriteAddress(AdminCompletionAt, _admin.CompletionAddress);
            _registers.Write32(ConfigurationAt, EntrySizes | Enable);
            var isUp = _wait.Poll(() => (_registers.Read32(StatusAt) & (Ready | Fatal)) != 0, _readyMilliseconds);
            var state = _registers.Read32(StatusAt);
            if (!isUp || (state & (Ready | Fatal)) != Ready)
                return _wait.IsCancelled ? Status.DeviceRemoved : isUp ? Status.DeviceError : Status.TimedOut;
            _isDead = false;

            // One queue of each kind; the least there is, so its answer does not matter.
            var last = (uint)(_io.Size - 1) << 16 | 1;
            status = Execute(_admin, _adminDone, new NvmeCommand { Opcode = SetFeatures, Dword10 = NumberOfQueues }, AdminMilliseconds, recover: false);
            if (status == Status.Ok)
            {
                status = Execute(_admin, _adminDone, new NvmeCommand
                {
                    Opcode = CreateCompletionQueue,
                    Data = _io.CompletionAddress,
                    Dword10 = last,
                    Dword11 = _interrupts ? 3u : 1u,         // contiguous, and interrupting through vector 0
                }, AdminMilliseconds, recover: false);
            }

            if (status == Status.Ok)
            {
                status = Execute(_admin, _adminDone, new NvmeCommand { Opcode = CreateSubmissionQueue, Data = _io.SubmissionAddress, Dword10 = last, Dword11 = 1 << 16 | 1 },
                    AdminMilliseconds, recover: false);
            }

            _isDead = status != Status.Ok;
            if (!_isDead && _powerStates != null)
            {
                SavePower();
                if (_isDead)
                    return BringUp();           // without them
            }

            if (!_isDead && _hasEvents)
            {
                Listen(isNew: true);
                _mustLook = true;
            }

            return status;
        }

        // It forgets that when it is reset. One that refuses is not asked again, and works all the same.
        private bool SavePower()
        {
            _powerStates.AsSpan().CopyTo(_info.Span);
            _info.SyncForDevice();
            var status = Execute(_admin, _adminDone, new NvmeCommand { Opcode = SetFeatures, Data = _info.PhysicalAddress, Dword10 = PowerTransitions, Dword11 = 1 }, AdminMilliseconds,
                recover: false);
            if (status != Status.Ok)
                _powerStates = null;
            return status == Status.Ok;
        }

        private Status Disable()
        {
            var configuration = _registers.Read32(ConfigurationAt);
            // One that is still becoming ready is not to be stopped yet (§3.1.5).
            if ((configuration & Enable) != 0)
                _wait.Poll(() => (_registers.Read32(StatusAt) & (Ready | Fatal)) != 0, _readyMilliseconds);
            _registers.Write32(ConfigurationAt, configuration & ~(Enable | ShutdownMask));
            if (_wait.Poll(() => (_registers.Read32(StatusAt) & Ready) == 0, _readyMilliseconds))
                return Status.Ok;
            return _wait.IsCancelled ? Status.DeviceRemoved : Status.TimedOut;
        }

        // An identify structure into _info.
        private Status Ask(uint what, uint space)
        {
            _info.Span.Slice(0, PageBytes).Clear();
            _info.SyncForDevice();
            var status = Execute(_admin, _adminDone, new NvmeCommand { Opcode = Identify, Namespace = space, Data = _info.PhysicalAddress, Dword10 = what }, AdminMilliseconds);
            _info.SyncForCpu();
            return status;
        }

        private Status Execute(NvmeQueue queue, Func<bool> isDone, in NvmeCommand command, int milliseconds, bool recover = true)
        {
            if (_isAbandoned)
                BringUp();
            if (_isDead)
                return Status.DeviceError;
            queue.Submit(command);
            var status = _wait.Until(isDone, milliseconds);
            if (status == Status.DeviceRemoved || (status == Status.Ok && !_isComplete))
            {
                _isAbandoned = true;
                return Status.DeviceRemoved;
            }

            if (status == Status.Ok && !queue.IsBroken)
                return queue.Failure == 0 ? Status.Ok : Status.DeviceError;
            _isDead = true;
            if (recover)
            {
                Debug.Print(status == Status.Ok ? "the controller gave a completion for no command; resetting it" : "the controller did not answer; resetting it");
                BringUp();
            }

            return status == Status.Ok ? Status.DeviceError : status;
        }

        private void WriteAddress(ulong at, ulong address)
        {
            _registers.Write32(at, (uint)address);
            _registers.Write32(at + 4, (uint)(address >> 32));
        }
    }
}
