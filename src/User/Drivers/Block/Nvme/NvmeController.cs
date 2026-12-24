#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Block.Nvme
{
    /// <summary>
    /// An NVMe controller (#70; NVMe 1.4) with the admin queue and one pair of I/O queues, which its namespaces share, one command
    /// at a time. A command that never ends, or a completion that makes no sense, has the controller reset and set up again: only
    /// then is the memory it was given the driver's again.
    /// </summary>
    internal sealed class NvmeController : IDiskController
    {
        public const int PageBytes = 4096;

        // Registers (§3.1).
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
        private const byte Identify = 0x06;
        private const byte SetFeatures = 0x09;
        private const uint NumberOfQueues = 7;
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
        private readonly bool _interrupts;
        private readonly DmaBuffer _list;               // the addresses of the data's pages after the first
        private readonly NvmeQueue _admin;
        private readonly NvmeQueue _io;
        private readonly int _readyMilliseconds;
        private readonly Func<bool> _adminDone;
        private readonly Func<bool> _ioDone;
        private NvmeDisk? _current;                     // whose request the I/O queue has
        private bool _isComplete;
        private bool _isDead;
        private bool _isAbandoned;                      // a request was given up while the controller still had it

        private NvmeController(RegisterBlock registers, CompletionWait wait, bool interrupts, DmaBuffer[] memory, int size, ulong stride, int readyMilliseconds)
        {
            _registers = registers;
            _wait = wait;
            _interrupts = interrupts;
            _admin = new NvmeQueue(memory[0], memory[1], registers, DoorbellsAt, DoorbellsAt + stride, size);
            _io = new NvmeQueue(memory[2], memory[3], registers, DoorbellsAt + 2 * stride, DoorbellsAt + 3 * stride, size);
            _list = memory[4];
            Data = memory[5];
            for (var page = 1; page < DataBytes / PageBytes; page++)
                _list.Write64((page - 1) * 8, Data.PhysicalAddress + (ulong)(page * PageBytes));
            _list.SyncForDevice();
            _readyMilliseconds = readyMilliseconds;
            _adminDone = () => _isComplete = _admin.TryComplete();
            _ioDone = () => (_isComplete = _io.TryComplete()) || _current!.IsCancelled;
        }

        public DmaBuffer Data { get; }

        public Gate Gate { get; } = new Gate();

        /// <summary>The most bytes one command moves.</summary>
        public uint MaxBytes { get; private set; } = DataBytes;

        public bool HasVolatileCache { get; private set; }

        /// <summary>
        /// Checks what the controller can do, without waiting for it. <see cref="Status.NotImplemented"/> when it lacks the NVM
        /// commands or 4 KiB pages.
        /// </summary>
        public static Status Open(RegisterBlock registers, Func<int, DmaBuffer?> allocate, CompletionWait wait, bool interrupts, out NvmeController? controller)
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
            var memory = new DmaBuffer[6];
            for (var i = 0; i < memory.Length; i++)
            {
                var bytes = i == 5 ? DataBytes : i == 4 ? PageBytes : i % 2 == 0 ? NvmeQueue.SubmissionBytes(size) : NvmeQueue.CompletionQueueBytes(size);
                var allocated = allocate(bytes);
                if (allocated == null)
                    return Status.QuotaExceeded;
                memory[i] = allocated;
            }

            var units = (int)(low >> 24);
            controller = new NvmeController(registers, wait, interrupts, memory, size, stride, (units == 0 ? 1 : units) * TimeoutUnitMilliseconds);
            return Status.Ok;
        }

        public Status FindDisks(List<IDisk> disks)
        {
            Gate.Enter();
            var status = Find(disks);
            Gate.Exit();
            return status;
        }

        public void Cancel() => _wait.Cancel();

        /// <summary>Tells it that it will lose power, so it writes its cache out, then stops it (§7.6.2).</summary>
        public void Stop(bool surprise)
        {
            if (surprise)
                return;
            Gate.Enter();
            var configuration = _registers.Read32(ConfigurationAt);
            if ((configuration & Enable) != 0 && (_registers.Read32(StatusAt) & Ready) != 0)
            {
                _registers.Write32(ConfigurationAt, configuration & ~ShutdownMask | NormalShutdown);
                CompletionWait.PollStopping(() => (_registers.Read32(StatusAt) & ShutdownStatusMask) == ShutdownDone, ShutdownMilliseconds);
            }

            _registers.Write32(ConfigurationAt, 0);
            CompletionWait.PollStopping(() => (_registers.Read32(StatusAt) & Ready) == 0, DisableMilliseconds);
            Gate.Exit();
        }

        /// <summary>Under <see cref="Gate"/>: moves <paramref name="bytes"/> of <see cref="Data"/>.</summary>
        public Status Transfer(NvmeDisk disk, ulong block, uint count, uint bytes, bool isWrite)
        {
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
            var data = Data.Span;
            var most = data[77];                        // as a power of 2, in pages; 0 for no limit
            if (most != 0 && most < 5)
                MaxBytes = (uint)PageBytes << most;
            HasVolatileCache = (data[525] & 1) != 0;
            var spaces = Data.Read32(516);

            var active = new uint[MaxNamespaces];
            var count = 0;
            status = Ask(IdentifyActive, 0);
            if (status == Status.Ok)
            {
                for (var i = 0; i < PageBytes / 4 && Data.Read32(i * 4) != 0; i++)
                {
                    if (count == MaxNamespaces)
                    {
                        Debug.Print("the controller has more than " + MaxNamespaces + " namespaces; the rest are left alone");
                        break;
                    }

                    active[count++] = Data.Read32(i * 4);
                }
            }
            else if (status == Status.DeviceError && !_isDead)
            {
                // Before version 1.1 there was no list, and namespaces were numbered from 1.
                for (uint i = 1; i <= spaces && count < MaxNamespaces; i++)
                    active[count++] = i;
            }
            else
            {
                return status;
            }

            for (var i = 0; i < count; i++)
            {
                status = Ask(IdentifyNamespace, active[i]);
                if (status == Status.DeviceRemoved)
                    return status;
                if (status == Status.Ok && NvmeDisk.TryRead(this, active[i], out var disk))
                    disks.Add(disk!);
                else
                    Debug.Print("namespace " + active[i] + " has a format this does not drive");
            }

            return Status.Ok;
        }

        // Resets the controller and makes its queues (§7.6.1).
        private Status BringUp()
        {
            _isDead = true;
            _isAbandoned = false;
            var status = Disable();
            if (status != Status.Ok)
                return status;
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
            return status;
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

        // An identify structure into the first page of Data.
        private Status Ask(uint what, uint space)
        {
            Data.Span.Slice(0, PageBytes).Clear();
            Data.SyncForDevice(0, PageBytes);
            var status = Execute(_admin, _adminDone, new NvmeCommand { Opcode = Identify, Namespace = space, Data = Data.PhysicalAddress, Dword10 = what }, AdminMilliseconds);
            Data.SyncForCpu(0, PageBytes);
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
