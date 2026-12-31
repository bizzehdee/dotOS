using System.Threading;
using DotKernel.Core;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.Arm64
{
    /// <summary>
    /// Arm's SMMUv3 (#73; IHI 0070 D.a) with stage 1 alone: a stream table, one context descriptor for each domain, and page tables in the CPU's own
    /// format. A stream without an entry is refused. The command queue's end is waited for; the event queue is read when it interrupts.
    /// </summary>
    internal sealed unsafe class SmmuIommu : IIommu
    {
        public const ulong RegisterBytes = 0x2_0000;    // two pages of 64 KiB

        private const uint Identification0 = 0x00;
        private const uint Identification1 = 0x04;
        private const uint Identification5 = 0x14;
        private const uint Control0 = 0x20;
        private const uint Control0Done = 0x24;
        private const uint Control1 = 0x28;
        private const uint Control2 = 0x2C;
        private const uint Bypass = 0x44;
        private const uint InterruptControl = 0x50;
        private const uint InterruptControlDone = 0x54;
        private const uint GlobalError = 0x60;
        private const uint GlobalErrorSeen = 0x64;
        private const uint StreamTableBase = 0x80;
        private const uint StreamTableShape = 0x88;
        private const uint CommandBase = 0x90;
        private const uint CommandHead = 0x98;
        private const uint CommandDone = 0x9C;
        private const uint EventBase = 0xA0;
        private const uint EventInterruptAddress = 0xB0;
        private const uint EventHead = 0x1_00A8;
        private const uint EventDone = 0x1_00AC;

        // Identification 0, 1 and 5.
        private const uint HasStage1 = 1 << 1;
        private const uint Has64BitTables = 1 << 3;
        private const uint LooksInCaches = 1 << 4;
        private const uint HasTranslatedRequests = 1 << 10;
        private const uint HasMsis = 1 << 13;
        private const uint BigEndianTables = 3;         // at 21
        private const uint TwoLevels = 1;               // at 27
        private const uint HasFixedAddresses = 3U << 29;
        private const uint CanOverrideTypes = 1U << 27;
        private const uint Has4KiBPages = 1 << 4;

        private const uint Enable = 1;
        private const uint EnableEvents = 1 << 2;
        private const uint EnableCommands = 1 << 3;
        private const uint CheckTranslated = 1 << 4;
        private const uint CoherentTablesAndQueues = 0xD75;     // write-back, inner shareable
        private const uint OwnInvalidations = 1 << 2;
        private const uint RecordUnknownStreams = 1 << 1;
        private const uint BypassAborts = 1U << 20;
        private const uint BypassUpdate = 1U << 31;
        private const uint EventInterrupt = 1 << 2;
        private const uint CommandError = 1;
        private const uint EventOverflow = 1U << 31;

        // A stream table for each PCI bus: 256 entries of 64 bytes.
        private const int Split = 8;
        private const int MaxStreamBits = 20;
        private const ulong StreamBytes = 64;
        private const ulong FrameBytes = 4096;
        private const uint Domains = 255;               // every SMMU has 8 bits of address space number
        private const ulong MemoryTypes = 0x0000_0000_0000_44FF;        // Arm64Mmu.MairLayout, which the page tables' indices are for
        private const int CommandsLog2 = 8;             // at most: one page each
        private const int EventsLog2 = 7;
        private const uint Polls = 50_000_000;          // seconds, whatever the machine

        private readonly PlatformAccess* _platform;
        private readonly ulong _registers;
        private readonly Iort _table;
        private readonly uint _node;
        private readonly uint _line;
        private readonly bool _isCoherent;
        private readonly bool _hasMsis;
        private readonly bool _canOverride;
        private readonly bool _isTwoLevel;
        private readonly int _streamBits;
        private readonly uint _outputSize;
        private readonly ulong _limit;
        private readonly int _commandsLog2;
        private readonly int _eventsLog2;
        private ulong* _streams;
        private ulong* _contexts;
        private ulong _contextsPhysical;
        private ulong* _commands;
        private ulong* _events;
        private uint _head;

        [KernelAllocates]
        private SmmuIommu(PlatformAccess* platform, ulong registers, in Iort table, uint node, uint line, bool isCoherent, uint id0, uint id1, uint id5)
        {
            _platform = platform;
            _registers = registers;
            _table = table;
            _node = node;
            _line = line;
            _isCoherent = isCoherent || (id0 & LooksInCaches) != 0;
            _hasMsis = (id0 & HasMsis) != 0;
            _canOverride = (id1 & CanOverrideTypes) != 0;
            _isTwoLevel = (id0 >> 27 & 3) == TwoLevels;
            _streamBits = Min((int)(id1 & 63), _isTwoLevel ? MaxStreamBits : Split);
            _outputSize = id5 & 7;
            _limit = 1UL << SmmuFormat.AddressBits(_outputSize);
            _commandsLog2 = Min((int)(id1 >> 21 & 31), CommandsLog2);
            _eventsLog2 = Min((int)(id1 >> 16 & 31), EventsLog2);
        }

        /// <summary>Turns the one with these registers on, refusing everything. Null, with the reason, when it cannot be used.</summary>
        [KernelAllocates]
        public static SmmuIommu TryStart(PlatformAccess* platform, ulong registers, in Iort table, uint node, uint line, bool isCoherent, out string problem)
        {
            var id0 = Instructions.MmioRead32((nuint)registers + Identification0);
            var id1 = Instructions.MmioRead32((nuint)registers + Identification1);
            var id5 = Instructions.MmioRead32((nuint)registers + Identification5);
            problem = id0 is 0 or uint.MaxValue ? "nothing answers at its address"
                : (id0 & HasStage1) == 0 || (id0 & Has64BitTables) == 0 || (id5 & Has4KiBPages) == 0 || (id0 >> 21 & 3) == BigEndianTables
                    ? "it does not know the CPU's page tables"
                : (id1 & HasFixedAddresses) != 0 ? "its tables or queues have fixed addresses"
                : (id1 >> 21 & 31) < 3 ? "its command queue is too small"
                : string.Empty;
            if (problem.Length != 0)
                return null;
            var iommu = new SmmuIommu(platform, registers, table, node, line, isCoherent, id0, id1, id5);
            if (iommu.TryTurnOn((id0 & HasTranslatedRequests) != 0))
                return iommu;
            problem = "it does not start";
            return null;
        }

        public string Name => "Arm SMMUv3";

        public uint LastDomain => Domains;

        public bool TranslatesMsis => true;

        // An entry that is not valid is never kept in a TLB.
        public bool OpeningNeedsFlush => false;

        public bool Covers(uint requesterId) => _table.TryFindStream(requesterId, _node, out _);

        public bool TryCreateTables(in PageTableMemory memory, out PhysAddr root) => PageTableEditor<Arm64PageTableFormat>.TryCreateRoot(memory, out root);

        public MapResult Map(in PageTableMemory memory, PhysAddr root, PhysAddr page, bool isRegisters) =>
            IdentityTables<Arm64PageTableFormat>.Map(memory, root, page, _limit, Cleaner, isRegisters ? PageFlags.CacheDevice : PageFlags.CacheWriteBack);

        public void Unmap(in PageTableMemory memory, PhysAddr root, PhysAddr page) => IdentityTables<Arm64PageTableFormat>.Unmap(memory, root, page, Cleaner);

        public void DestroyTables(in PageTableMemory memory, PhysAddr root) => IdentityTables<Arm64PageTableFormat>.Destroy(memory, root);

        public bool TryAttach(uint requesterId, PhysAddr root, uint domain)
        {
            if (!_table.TryFindStream(requesterId, _node, out var stream) || !TryFindEntry(stream, create: true, out var entry))
                return false;
            var context = _contexts + domain * 8;
            context[1] = root.Value;
            context[2] = 0;
            context[3] = MemoryTypes;
            for (var i = 4; i < 8; i++)
                context[i] = 0;
            context[0] = SmmuFormat.Context(domain, _outputSize, _isCoherent);
            Clean((ulong)context, StreamBytes);
            entry[1] = SmmuFormat.StreamAttributes(_isCoherent, _canOverride);
            for (var i = 2; i < 8; i++)
                entry[i] = 0;
            Clean((ulong)entry, StreamBytes);
            Interlocked.MemoryBarrier();                // it is whole before it is valid
            Volatile.Write(ref entry[0], SmmuFormat.Stream(_contextsPhysical + domain * StreamBytes));
            Clean((ulong)entry, sizeof(ulong));
            return TryRun(SmmuFormat.InvalidateStream(stream), 0, SmmuFormat.InvalidateSpace(domain));
        }

        public void Detach(uint requesterId)
        {
            if (!_table.TryFindStream(requesterId, _node, out var stream) || !TryFindEntry(stream, create: false, out var entry))
                return;
            Volatile.Write(ref entry[0], 0);
            Clean((ulong)entry, sizeof(ulong));
            // Whether it answers shows at the flush that follows.
            TryRun(SmmuFormat.InvalidateStream(stream), 0);
        }

        public bool TryFlush(uint domain) => TryRun(SmmuFormat.InvalidateSpace(domain), 0);

        // The specification has its wired interrupts edge-triggered.
        public bool TryGetFaultLine(out IrqLine line)
        {
            line = new IrqLine(_line, IrqTrigger.Edge, IrqPolarity.ActiveHigh);
            return _line != 0;
        }

        public bool TryRestore() => false;

        public void ReportFaults()
        {
            if (_hasMsis)
                Instructions.MmioWrite64((nuint)_registers + EventInterruptAddress, 0);     // the wire, and no MSI
            Instructions.MmioWrite32((nuint)_registers + InterruptControl, EventInterrupt);
        }

        public bool TryTakeFault(out IommuFault fault)
        {
            fault = default;
            var wrap = (2U << _eventsLog2) - 1;
            while (true)
            {
                var head = Instructions.MmioRead32((nuint)_registers + EventHead);
                var done = Instructions.MmioRead32((nuint)_registers + EventDone);
                if (((head ^ done) & wrap) == 0)
                {
                    // Records were lost: seen.
                    if (((head ^ done) & EventOverflow) != 0)
                        Instructions.MmioWrite32((nuint)_registers + EventDone, (done & wrap) | (head & EventOverflow));
                    return false;
                }

                var record = _events + (done & ((1U << _eventsLog2) - 1)) * 4;
                Arm64Cpu.SyncDma((ulong)record, 32, 2);         // which also orders the reads after the head's
                var first = Volatile.Read(ref record[0]);
                var second = Volatile.Read(ref record[1]);
                var address = Volatile.Read(ref record[2]);
                Interlocked.MemoryBarrier();
                Instructions.MmioWrite32((nuint)_registers + EventDone, ((done + 1) & wrap) | (done & EventOverflow));
                if (!SmmuFormat.TryReadEvent(first, second, out var stream, out var type, out var isWrite, out var hasAddress))
                    continue;
                if (!_table.TryFindRequester(stream, _node, out var requesterId))
                    requesterId = stream;
                fault = hasAddress ? new IommuFault(requesterId, address, isWrite, type) : new IommuFault(requesterId, type);
                return true;
            }
        }

        private static int Min(int a, int b) => a < b ? a : b;

        private delegate*<ulong, ulong, void> Cleaner => _isCoherent ? null : &Arm64Iommu.Clean;

        // Everything is refused from the start, also while it is off: firmware may have left it on, or open.
        private bool TryTurnOn(bool hasTranslatedRequests)
        {
            Instructions.MmioWrite32((nuint)_registers + Bypass, BypassUpdate | BypassAborts);
            if (!TryWait(Bypass, BypassUpdate, 0) || !TrySet(Control0, Control0Done, 0) || !TrySet(InterruptControl, InterruptControlDone, 0))
                return false;

            var entries = _isTwoLevel && _streamBits > Split ? 1UL << (_streamBits - Split) : 1UL << _streamBits;
            var tableBytes = entries * (IsSplit ? sizeof(ulong) : StreamBytes);
            var streams = Allocate(tableBytes);
            _contextsPhysical = Allocate((Domains + 1) * StreamBytes);
            var commands = Allocate(FrameBytes);
            var events = Allocate(FrameBytes);
            if (streams == 0 || _contextsPhysical == 0 || commands == 0 || events == 0)
                return false;
            _streams = (ulong*)(_platform->DirectMapOffset + streams);
            _contexts = (ulong*)(_platform->DirectMapOffset + _contextsPhysical);
            _commands = (ulong*)(_platform->DirectMapOffset + commands);
            _events = (ulong*)(_platform->DirectMapOffset + events);

            Instructions.MmioWrite32((nuint)_registers + Control1, _isCoherent ? CoherentTablesAndQueues : 0);
            Instructions.MmioWrite32((nuint)_registers + Control2, OwnInvalidations | RecordUnknownStreams);
            Instructions.MmioWrite64((nuint)_registers + StreamTableBase, streams);
            Instructions.MmioWrite32((nuint)_registers + StreamTableShape, (uint)_streamBits | (IsSplit ? 1U << 16 | (uint)Split << 6 : 0));
            Instructions.MmioWrite64((nuint)_registers + CommandBase, commands | (uint)_commandsLog2);
            Instructions.MmioWrite32((nuint)_registers + CommandHead, 0);
            Instructions.MmioWrite32((nuint)_registers + CommandDone, 0);
            Instructions.MmioWrite64((nuint)_registers + EventBase, events | (uint)_eventsLog2);
            Instructions.MmioWrite32((nuint)_registers + EventHead, 0);
            Instructions.MmioWrite32((nuint)_registers + EventDone, 0);
            Instructions.MmioWrite32((nuint)_registers + GlobalErrorSeen, Instructions.MmioRead32((nuint)_registers + GlobalError));

            // A device may say that it translated an address itself; without the check that goes past all tables.
            var control = EnableCommands | (hasTranslatedRequests ? CheckTranslated : 0);
            if (!TrySet(Control0, Control0Done, control)
                || !TryRun(SmmuFormat.InvalidateAllStreams, SmmuFormat.AllStreams, SmmuFormat.InvalidateAllSpaces))
                return false;
            control |= EnableEvents;
            return TrySet(Control0, Control0Done, control) && TrySet(Control0, Control0Done, control | Enable);
        }

        private bool IsSplit => _isTwoLevel && _streamBits > Split;

        // Aligned to its size, as every table here has to be.
        private ulong Allocate(ulong bytes)
        {
            ulong frames = 1;
            while (frames * FrameBytes < bytes)
                frames *= 2;
            var physical = _platform->AllocateFrames(frames, frames);
            if (physical != 0)
                Clean(_platform->DirectMapOffset + physical, frames * FrameBytes);
            return physical;
        }

        private bool TrySet(uint register, uint done, uint value)
        {
            Instructions.MmioWrite32((nuint)_registers + register, value);
            return TryWait(done, uint.MaxValue, value);
        }

        private bool TryWait(uint register, uint mask, uint wanted)
        {
            for (uint i = 0; i < Polls; i++)
            {
                if ((Instructions.MmioRead32((nuint)_registers + register) & mask) == wanted)
                    return true;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        // Eight words; without `create`, only when its table is there.
        private bool TryFindEntry(uint stream, bool create, out ulong* entry)
        {
            entry = null;
            if (stream >> _streamBits != 0)
                return false;
            if (!IsSplit)
            {
                entry = _streams + stream * 8;
                return true;
            }

            var level1 = _streams + (stream >> Split);
            if (*level1 == 0)
            {
                var table = create ? Allocate(StreamBytes << Split) : 0;
                if (table == 0)
                    return false;
                Interlocked.MemoryBarrier();            // empty before it can be found
                Volatile.Write(ref *level1, SmmuFormat.StreamTable(table, Split + 1));
                Clean((ulong)level1, sizeof(ulong));
            }

            entry = (ulong*)(_platform->DirectMapOffset + SmmuFormat.StreamTableAddress(*level1)) + (stream & ((1U << Split) - 1)) * 8;
            return true;
        }

        private void Clean(ulong address, ulong bytes)
        {
            if (!_isCoherent)
                Arm64Iommu.Clean(address, bytes);
        }

        // One command with its second word, perhaps another without, and then a sync whose end is waited for.
        private bool TryRun(ulong first, ulong firstMore, ulong second = 0)
        {
            Queue(first, firstMore);
            if (second != 0)
                Queue(second, 0);
            Queue(SmmuFormat.Sync, 0);
            Instructions.DataSynchronizationBarrierSystem();
            Instructions.MmioWrite32((nuint)_registers + CommandHead, _head);
            for (uint i = 0; i < Polls; i++)
            {
                if ((Instructions.MmioRead32((nuint)_registers + CommandDone) & ((2U << _commandsLog2) - 1)) == _head)
                    return true;
                if (((Instructions.MmioRead32((nuint)_registers + GlobalError) ^ Instructions.MmioRead32((nuint)_registers + GlobalErrorSeen)) & CommandError) != 0)
                    return false;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        // The head has one bit more than the queue has entries.
        private void Queue(ulong low, ulong high)
        {
            var command = _commands + (_head & ((1U << _commandsLog2) - 1)) * 2;
            command[0] = low;
            command[1] = high;
            Clean((ulong)command, 16);
            _head = (_head + 1) & ((2U << _commandsLog2) - 1);
        }
    }
}
