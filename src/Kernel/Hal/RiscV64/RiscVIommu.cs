using System.Threading;
using DotKernel.Core;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.RiscV64
{
    /// <summary>
    /// The RISC-V IOMMU (#73; specification 20260222) as a platform device. A directory in memory has a context for each device, with first-stage
    /// page tables in the CPU's own format. A device without one is refused. Its two queues are polled: commands because their end is waited for,
    /// faults when it interrupts.
    /// </summary>
    internal sealed unsafe class RiscVIommu : IIommu
    {
        public const ulong RegisterBytes = 4096;

        private const uint Capabilities = 0;
        private const uint Features = 8;
        private const uint Directory = 16;
        private const uint CommandBase = 24;
        private const uint CommandHead = 32;
        private const uint CommandTail = 36;
        private const uint FaultBase = 40;
        private const uint FaultHead = 48;
        private const uint FaultTail = 52;
        private const uint CommandControl = 72;
        private const uint FaultControl = 76;
        private const uint PageRequestControl = 80;
        private const uint InterruptPending = 84;
        private const uint InterruptVectors = 760;

        private const uint VersionMask = 0xF0;
        private const uint Version1 = 0x10;
        private const ulong HasSv39 = 1UL << 9;
        private const ulong HasSv48 = 1UL << 10;
        private const ulong HasMsiTables = 1UL << 22;
        private const ulong HasPageRequests = 1UL << 25;
        private const int InterruptShift = 28;
        private const uint InterruptsWired = 1;
        private const uint InterruptsBoth = 2;
        private const uint FeatureBigEndian = 1;
        private const uint FeatureWired = 2;

        private const ulong DirectoryModeMask = 15;
        private const ulong DirectoryOff = 0;
        private const ulong DirectoryBusy = 1UL << 4;

        private const uint QueueEnable = 1;
        private const uint QueueInterrupt = 2;
        private const uint QueueErrors = 7U << 8;       // memory fault, time-out or overflow, illegal command
        private const uint QueueOn = 1U << 16;
        private const uint QueueBusy = 1U << 17;
        private const uint FaultPending = 2;            // in InterruptPending

        // One page each: 256 commands of 16 bytes, 128 records of 32.
        private const int CommandsLog2 = 8;
        private const int FaultsLog2 = 7;
        private const ulong PageBytes = 4096;

        private const uint Polls = 50_000_000;          // seconds, whatever the machine

        private readonly PlatformAccess* _platform;
        private readonly ulong _registers;
        private readonly IdMap _devices;
        private readonly uint _phandle;
        private readonly uint _line;
        private readonly bool _isSv48;
        private readonly bool _isExtended;
        private bool _isWired;
        private int _levels;
        private ulong _root;
        private ulong* _commands;
        private ulong* _faults;

        [KernelAllocates]
        private RiscVIommu(PlatformAccess* platform, ulong registers, IdMap devices, uint phandle, uint line, ulong capabilities)
        {
            _platform = platform;
            _registers = registers;
            _devices = devices;
            _phandle = phandle;
            _line = line;
            _isSv48 = (capabilities & HasSv48) != 0;
            _isExtended = (capabilities & HasMsiTables) != 0;
        }

        /// <summary>Turns the one with these registers on, refusing everything. Null, with the reason, when it cannot be used.</summary>
        /// <param name="line">Its first interrupt, 0 for none.</param>
        [KernelAllocates]
        public static RiscVIommu TryStart(PlatformAccess* platform, ulong registers, IdMap devices, uint phandle, uint line, out string problem)
        {
            var capabilities = Instructions.MmioRead64(registers + Capabilities);
            problem = ((uint)capabilities & VersionMask) != Version1 ? "its version is not known"
                : (capabilities & (HasSv39 | HasSv48)) == 0 ? "it has neither Sv39 nor Sv48"
                : (Instructions.MmioRead32(registers + Features) & FeatureBigEndian) != 0 ? "it is big-endian"
                : string.Empty;
            if (problem.Length != 0)
                return null;
            var iommu = new RiscVIommu(platform, registers, devices, phandle, line, capabilities);
            if (iommu.TryTurnOn(capabilities))
                return iommu;
            problem = "it does not start";
            return null;
        }

        public string Name => "RISC-V IOMMU";

        public uint LastDomain => 0xF_FFFF;

        // With no MSI table in the context, a write to an IMSIC is one as any other.
        public bool TranslatesMsis => true;

        public bool Covers(uint requesterId) => _devices.TryFind(requesterId, _phandle, out _);

        public bool TryCreateTables(in PageTableMemory memory, out PhysAddr root) => PageTableEditor<Sv48PageTableFormat>.TryCreateRoot(memory, out root);

        // A request without a process id counts as user mode.
        public MapResult Map(in PageTableMemory memory, PhysAddr root, PhysAddr page)
        {
            const PageFlags flags = PageFlags.Read | PageFlags.Write | PageFlags.User;
            // An address in the upper half would be another one to the IOMMU, sign-extended.
            if (page.Value >> (_isSv48 ? 47 : 38) != 0)
                return MapResult.NotCanonical;
            var result = _isSv48 ? PageTableEditor<Sv48PageTableFormat>.Map(memory, root, new VirtAddr(page.Value), page, flags, PageSize.Size4K)
                : PageTableEditor<Sv39PageTableFormat>.Map(memory, root, new VirtAddr(page.Value), page, flags, PageSize.Size4K);
            Interlocked.MemoryBarrier();
            return result;
        }

        public void Unmap(in PageTableMemory memory, PhysAddr root, PhysAddr page)
        {
            if (_isSv48)
                PageTableEditor<Sv48PageTableFormat>.Unmap(memory, root, new VirtAddr(page.Value), PageSize.Size4K);
            else
                PageTableEditor<Sv39PageTableFormat>.Unmap(memory, root, new VirtAddr(page.Value), PageSize.Size4K);
        }

        public void DestroyTables(in PageTableMemory memory, PhysAddr root)
        {
            if (_isSv48)
                PageTableEditor<Sv48PageTableFormat>.DestroyUserHalf(memory, root, 256, &KeepLeaf);
            else
                PageTableEditor<Sv39PageTableFormat>.DestroyUserHalf(memory, root, 256, &KeepLeaf);
            memory.FreeFrame(root.Value);
        }

        public bool TryAttach(uint requesterId, PhysAddr root, uint domain)
        {
            if (!TryFindContext(requesterId, create: true, out var context, out var device))
                return false;
            context[1] = 0;                             // no second stage
            context[2] = RiscVIommuFormat.Attributes(domain);
            context[3] = RiscVIommuFormat.FirstStage(root.Value, _isSv48);
            for (var i = 4; i < ContextWords; i++)
                context[i] = 0;
            Interlocked.MemoryBarrier();                // it is whole before it is valid
            Volatile.Write(ref context[0], RiscVIommuFormat.Valid);
            return TryRun(RiscVIommuFormat.InvalidateDevice(device));
        }

        public void Detach(uint requesterId)
        {
            if (!TryFindContext(requesterId, create: false, out var context, out var device))
                return;
            Volatile.Write(ref context[0], 0);
            // Whether it answers shows at the flush that follows.
            TryRun(RiscVIommuFormat.InvalidateDevice(device));
        }

        public bool TryFlush(uint domain) => TryRun(RiscVIommuFormat.InvalidateSpace(domain));

        public bool TryGetFaultLine(out IrqLine line)
        {
            line = new IrqLine(_line, IrqTrigger.Edge, IrqPolarity.ActiveHigh);
            return _isWired && _line != 0;
        }

        public bool TryTakeFault(out IommuFault fault)
        {
            fault = default;
            Instructions.MmioWrite32(_registers + InterruptPending, FaultPending);
            while (true)
            {
                var head = Instructions.MmioRead32(_registers + FaultHead);
                if (head == Instructions.MmioRead32(_registers + FaultTail))
                {
                    // It records nothing more while it says that the queue was full.
                    var control = Instructions.MmioRead32(_registers + FaultControl);
                    if ((control & QueueErrors) != 0)
                        Instructions.MmioWrite32(_registers + FaultControl, control);
                    return false;
                }

                Instructions.FenceIo();
                var record = _faults + (head & ((1u << FaultsLog2) - 1)) * 4;
                var word = Volatile.Read(ref record[0]);
                var address = Volatile.Read(ref record[2]);
                Instructions.FenceIo();
                Instructions.MmioWrite32(_registers + FaultHead, (head + 1) & ((1u << FaultsLog2) - 1));
                if (!RiscVIommuFormat.TryReadFault(word, out var device, out var cause, out var isWrite))
                    continue;
                if (!_devices.TryFindRequester(device, _phandle, out var requesterId))
                    requesterId = device;
                fault = new IommuFault(requesterId, address, isWrite, cause);
                return true;
            }
        }

        private int ContextWords => _isExtended ? 8 : 4;

        // Firmware may have left it on: off first, and its queues too.
        private bool TryTurnOn(ulong capabilities)
        {
            if (!TryWriteDirectory(DirectoryOff) || !TryStopQueue(CommandControl) || !TryStopQueue(FaultControl)
                || ((capabilities & HasPageRequests) != 0 && !TryStopQueue(PageRequestControl)))
                return false;
            var interrupts = (uint)(capabilities >> InterruptShift) & 3;
            if (interrupts is InterruptsWired or InterruptsBoth)
            {
                Instructions.MmioWrite32(_registers + Features, FeatureWired);
                _isWired = (Instructions.MmioRead32(_registers + Features) & FeatureWired) != 0;
            }

            Instructions.MmioWrite64(_registers + InterruptVectors, 0);      // every cause on the first
            var commands = _platform->AllocateFrames(1, 1);
            var faults = _platform->AllocateFrames(1, 1);
            _root = _platform->AllocateFrames(1, 1);
            if (commands == 0 || faults == 0 || _root == 0)
                return false;
            _commands = (ulong*)(_platform->DirectMapOffset + commands);
            _faults = (ulong*)(_platform->DirectMapOffset + faults);

            Instructions.MmioWrite64(_registers + CommandBase, RiscVIommuFormat.Pointer(commands) | (CommandsLog2 - 1));
            Instructions.MmioWrite32(_registers + CommandTail, 0);
            Instructions.MmioWrite64(_registers + FaultBase, RiscVIommuFormat.Pointer(faults) | (FaultsLog2 - 1));
            Instructions.MmioWrite32(_registers + FaultHead, 0);
            if (!TryStartQueue(CommandControl, QueueEnable) || !TryStartQueue(FaultControl, QueueEnable | (_isWired ? QueueInterrupt : 0)))
                return false;

            // What firmware's tables left in its caches goes before ours are used.
            Instructions.FenceIo();
            if (!TryRun(RiscVIommuFormat.InvalidateAllSpaces) || !TryRun(RiscVIommuFormat.InvalidateAllDevices))
                return false;
            for (_levels = 3; _levels > 0; _levels--)
            {
                var mode = (ulong)_levels + 1;
                if (!TryWriteDirectory(RiscVIommuFormat.Pointer(_root) | mode))
                    return false;
                if ((Instructions.MmioRead64(_registers + Directory) & DirectoryModeMask) == mode)
                    return true;
                if (!TryWriteDirectory(DirectoryOff))
                    return false;
            }

            return false;
        }

        // The context of a device; without `create`, only when its tables are there.
        private bool TryFindContext(uint requesterId, bool create, out ulong* context, out uint device)
        {
            context = null;
            if (!_devices.TryFind(requesterId, _phandle, out device) || device > RiscVIommuFormat.LastDevice(_levels, _isExtended))
                return false;
            var table = _root;
            for (var level = _levels - 1; level > 0; level--)
            {
                var entry = (ulong*)(_platform->DirectMapOffset + table) + RiscVIommuFormat.Index(device, level, _isExtended);
                if ((*entry & RiscVIommuFormat.Valid) == 0)
                {
                    var next = create ? _platform->AllocateFrames(1, 1) : 0;
                    if (next == 0)
                        return false;
                    Interlocked.MemoryBarrier();        // empty before it can be found
                    Volatile.Write(ref *entry, RiscVIommuFormat.Pointer(next) | RiscVIommuFormat.Valid);
                }

                table = RiscVIommuFormat.Address(*entry);
            }

            context = (ulong*)(_platform->DirectMapOffset + table) + RiscVIommuFormat.Index(device, 0, _isExtended) * (uint)ContextWords;
            return true;
        }

        // The command, and then a fence whose end is waited for.
        private bool TryRun(ulong command)
        {
            const uint last = (1u << CommandsLog2) - 1;
            var tail = Instructions.MmioRead32(_registers + CommandTail) & last;
            Queue(tail, command);
            Queue((tail + 1) & last, RiscVIommuFormat.Fence);
            tail = (tail + 2) & last;
            Instructions.FenceIo();                     // what the tables say, and the commands, before it is told
            Instructions.MmioWrite32(_registers + CommandTail, tail);
            for (uint i = 0; i < Polls; i++)
            {
                if (Instructions.MmioRead32(_registers + CommandHead) == tail)
                {
                    Instructions.FenceIo();
                    return true;
                }

                if ((Instructions.MmioRead32(_registers + CommandControl) & QueueErrors) != 0)
                    return false;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        private void Queue(uint at, ulong command)
        {
            _commands[at * 2] = command;
            _commands[at * 2 + 1] = 0;
        }

        private bool TryWriteDirectory(ulong value)
        {
            if (!TryWaitDirectory())
                return false;
            // Its place must not change when it is turned off.
            if (value == DirectoryOff)
                value = Instructions.MmioRead64(_registers + Directory) & ~DirectoryModeMask;
            Instructions.FenceIo();
            Instructions.MmioWrite64(_registers + Directory, value);
            return TryWaitDirectory();
        }

        private bool TryWaitDirectory()
        {
            for (uint i = 0; i < Polls; i++)
            {
                if ((Instructions.MmioRead64(_registers + Directory) & DirectoryBusy) == 0)
                    return true;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        private bool TryStopQueue(uint control)
        {
            if (!TryWaitQueue(control, QueueBusy, 0))
                return false;
            Instructions.MmioWrite32(_registers + control, 0);
            return TryWaitQueue(control, QueueBusy | QueueOn, 0);
        }

        private bool TryStartQueue(uint control, uint bits)
        {
            Instructions.FenceIo();
            Instructions.MmioWrite32(_registers + control, bits);
            return TryWaitQueue(control, QueueBusy | QueueOn, QueueOn);
        }

        private bool TryWaitQueue(uint control, uint mask, uint wanted)
        {
            for (uint i = 0; i < Polls; i++)
            {
                if ((Instructions.MmioRead32(_registers + control) & mask) == wanted)
                    return true;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        // The memory is its owner's to free.
        private static void KeepLeaf(ulong physical, ulong bytes)
        {
        }
    }
}
