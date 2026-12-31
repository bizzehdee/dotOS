using System.Threading;
using DotKernel.Core;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// AMD's IOMMU (#73; specification 48882 revision 3.05): a table with an entry for each device, host page tables, the command buffer, whose
    /// end is waited for, and the event log. An entry refuses everything until a device is attached. It looks in the CPU's caches. MSIs do not
    /// go through the page tables.
    /// </summary>
    internal sealed unsafe class AmdViIommu : IIommu
    {
        /// <summary>What it needs of its registers to be mapped.</summary>
        public const ulong RegisterBytes = 16384;

        private const uint DeviceTable = 0x00;
        private const uint CommandBuffer = 0x08;
        private const uint EventLog = 0x10;
        private const uint Control = 0x18;
        private const uint ExclusionBase = 0x20;
        private const uint ExclusionLimit = 0x28;
        private const uint Features = 0x30;
        private const uint CommandHead = 0x2000;
        private const uint CommandTail = 0x2008;
        private const uint EventHead = 0x2010;
        private const uint EventTail = 0x2018;
        private const uint Status = 0x2020;

        private const ulong On = 1;                     // in Control
        private const ulong LogsEvents = 1UL << 2;
        private const ulong RaisesEvents = 1UL << 3;
        private const ulong Snoops = 1UL << 10;
        private const ulong RunsCommands = 1UL << 12;

        private const ulong EventsLost = 1;             // in Status, written 1 to clear
        private const ulong HasEvents = 1UL << 1;
        private const ulong EventsRun = 1UL << 3;
        private const ulong CommandsRun = 1UL << 4;
        private const ulong AnyRuns = EventsRun | CommandsRun | 1UL << 7 | 1UL << 8;    // and the logs of page requests and of guests

        private const uint CapabilityIsIommu = 0x0F;    // the capability's id
        private const uint CachesWhatIsAbsent = 1U << 26;
        private const uint HasFeatures = 1U << 27;
        private const ulong ForgetsAllAtOnce = 1UL << 6;    // in Features

        private const ulong LengthOfAPage = 8UL << 56;  // 256 records of 16 bytes
        private const uint Records = 256;
        private const uint Polls = 50_000_000;          // seconds, whatever the machine
        private const ulong EntryBytes = 32;
        private const ulong TableBytes = 0x1_0000 * EntryBytes;

        private readonly PlatformAccess* _platform;
        private readonly ulong _registers;
        private readonly Ivrs _table;
        private readonly int _index;
        private readonly uint _function;
        private readonly ulong _limit;
        private readonly bool _forgetsAllAtOnce;
        private readonly byte _flags;
        private ulong* _devices;
        private ulong* _commands;
        private ulong* _events;
        private ulong* _status;
        private ulong _statusPhysical;
        private ulong _control;
        private uint _tail;
        private uint _eventHead;
        private ulong _waits;
        private uint _msiCapability;                    // 0 while faults are not reported
        private ulong _msiAddress;
        private uint _msiData;

        [KernelAllocates]
        private AmdViIommu(PlatformAccess* platform, ulong registers, in Ivrs table, int index, uint function, uint capability, byte flags)
        {
            _platform = platform;
            _registers = registers;
            _table = table;
            _index = index;
            _function = function;
            _flags = flags;
            _limit = 1UL << table.AddressBits;
            OpeningNeedsFlush = (capability & CachesWhatIsAbsent) != 0;
            _forgetsAllAtOnce = (capability & HasFeatures) != 0 && (Instructions.MmioRead64(registers + Features) & ForgetsAllAtOnce) != 0;
        }

        /// <summary>Turns on the unit of this number, with its registers mapped, refusing everything. Null, with the reason, when it cannot be used.</summary>
        /// <param name="flags">What the firmware recommends for how it reads memory.</param>
        [KernelAllocates]
        public static AmdViIommu TryStart(PlatformAccess* platform, ulong registers, in Ivrs table, int index, uint function, uint capabilityAt, byte flags,
            out string problem)
        {
            var capability = PciConfiguration.Read(function, capabilityAt);
            problem = capabilityAt < 0x40 || (capability & 0xFF) != CapabilityIsIommu ? "no IOMMU is at the function that its table names"
                : Instructions.MmioRead64(registers + Control) == ulong.MaxValue ? "nothing answers at its address"
                : string.Empty;
            if (problem.Length != 0)
                return null;
            var iommu = new AmdViIommu(platform, registers, table, index, function, capability, flags);
            if (iommu.TryAllocate() && iommu.TryTurnOn())
                return iommu;
            problem = "it does not start";
            return null;
        }

        public string Name => "AMD-Vi";

        public uint LastDomain => 0xFFFF;

        public bool TranslatesMsis => false;

        public bool OpeningNeedsFlush { get; }

        public bool Covers(uint requesterId) => _table.IsBehind(_index, requesterId, out _);

        public bool TryCreateTables(in PageTableMemory memory, out PhysAddr root) => PageTableEditor<AmdViPageTableFormat>.TryCreateRoot(memory, out root);

        public MapResult Map(in PageTableMemory memory, PhysAddr root, PhysAddr page, bool isRegisters) =>
            IdentityTables<AmdViPageTableFormat>.Map(memory, root, page, _limit, null);

        public void Unmap(in PageTableMemory memory, PhysAddr root, PhysAddr page) => IdentityTables<AmdViPageTableFormat>.Unmap(memory, root, page, null);

        public void DestroyTables(in PageTableMemory memory, PhysAddr root) => IdentityTables<AmdViPageTableFormat>.Destroy(memory, root);

        public bool TryAttach(uint requesterId, PhysAddr root, uint domain)
        {
            var entry = EntryOf(requesterId);
            _table.IsBehind(_index, requesterId, out var settings);
            entry[1] = AmdViFormat.Domain(domain, settings);
            Interlocked.MemoryBarrier();                // it still refuses until its first word says otherwise
            Volatile.Write(ref entry[0], AmdViFormat.Through(root.Value));
            return TryInvalidate(requesterId, domain);
        }

        public void Detach(uint requesterId)
        {
            var entry = EntryOf(requesterId);
            Volatile.Write(ref entry[0], AmdViFormat.Refused);
            // Whether it answers shows at the flush that follows.
            TryInvalidate(requesterId, AmdViFormat.DomainOf(entry[1]));
        }

        public bool TryFlush(uint domain)
        {
            Queue(AmdViFormat.InvalidatePages(domain), AmdViFormat.InvalidatePagesSecond);
            return TryFinish();
        }

        // An MSI of its own function, which it does not remap.
        public bool TryGetFaultLine(out IrqLine line)
        {
            line = default;
            if (!PciConfiguration.TryFindCapability(_function, PciConfiguration.MsiCapability, out var at)
                || !X64Irq.TryAllocateMsi(0, out var number, out _msiAddress, out _msiData))
                return false;
            _msiCapability = at;
            line = new IrqLine(number, IrqTrigger.Edge, IrqPolarity.ActiveHigh);
            return true;
        }

        public void ReportFaults()
        {
            PciConfiguration.EnableMsi(_function, _msiCapability, _msiAddress, _msiData);
            _control |= RaisesEvents;
            Instructions.MmioWrite64(_registers + Control, _control);
        }

        public bool TryRestore()
        {
            var reportsFaults = (_control & RaisesEvents) != 0;
            // What was logged and nobody read.
            for (var i = 0; i < Records * 2; i++)
                _events[i] = 0;
            if (!TryTurnOn())
                return false;
            if (reportsFaults)
                ReportFaults();
            return true;
        }

        public bool TryTakeFault(out IommuFault fault)
        {
            fault = default;
            while (true)
            {
                if (IsLogEmpty())
                {
                    // Cleared before looking again: an event from then on raises the interrupt anew.
                    Instructions.MmioWrite64(_registers + Status, HasEvents);
                    if (IsLogEmpty())
                    {
                        RestartLog();
                        return false;
                    }
                }

                var record = _events + _eventHead * 2;
                // The tail can be seen before the record is.
                var first = Volatile.Read(ref record[0]);
                for (uint i = 0; first >> 60 == 0 && i < Polls / Records; i++)
                {
                    Instructions.SpinWaitHint();
                    first = Volatile.Read(ref record[0]);
                }

                var isFault = AmdViFormat.TryReadEvent(first, record[1], out fault);
                Volatile.Write(ref record[0], 0);
                _eventHead = (_eventHead + 1) % Records;
                Instructions.MmioWrite64(_registers + EventHead, _eventHead * 16UL);
                if (isFault)
                    return true;
            }
        }

        private bool IsLogEmpty() => (Instructions.MmioRead64(_registers + EventTail) >> 4) % Records == _eventHead;

        // It logs nothing more once an event was lost (section 2.5.1).
        private void RestartLog()
        {
            if ((Instructions.MmioRead64(_registers + Status) & EventsLost) == 0 || !TryWait(EventsRun, 0))
                return;
            Instructions.MmioWrite64(_registers + Control, _control & ~LogsEvents);
            Instructions.MmioWrite64(_registers + Status, EventsLost);
            Instructions.MmioWrite64(_registers + Control, _control);
        }

        // The table allows nothing yet.
        private bool TryAllocate()
        {
            var devices = _platform->AllocateFrames(TableBytes / 4096, 1);
            var commands = _platform->AllocateFrames(1, 1);
            var events = _platform->AllocateFrames(1, 1);
            _statusPhysical = _platform->AllocateFrames(1, 1);
            if (devices == 0 || commands == 0 || events == 0 || _statusPhysical == 0)
                return false;
            _devices = (ulong*)(_platform->DirectMapOffset + devices);
            _commands = (ulong*)(_platform->DirectMapOffset + commands);
            _events = (ulong*)(_platform->DirectMapOffset + events);
            _status = (ulong*)(_platform->DirectMapOffset + _statusPhysical);
            for (uint id = 0; id <= 0xFFFF; id++)
            {
                // Messages of system management go on, as the firmware knows who sends them: they are not accesses to memory.
                EntryOf(id)[0] = AmdViFormat.Refused;
                if (_table.IsBehind(_index, id, out var settings))
                    EntryOf(id)[1] = AmdViFormat.Domain(0, settings);
            }

            return true;
        }

        // Firmware may have left it on: all off, and then on with the table that there is.
        private bool TryTurnOn()
        {
            Instructions.MmioWrite64(_registers + Control, 0);
            if (!TryWait(AnyRuns, 0))
                return false;
            _tail = 0;
            _eventHead = 0;
            Interlocked.MemoryBarrier();
            Instructions.MmioWrite64(_registers + DeviceTable, PhysicalOf(_devices) | (TableBytes / 4096 - 1));
            Instructions.MmioWrite64(_registers + CommandBuffer, PhysicalOf(_commands) | LengthOfAPage);
            Instructions.MmioWrite64(_registers + CommandHead, 0);
            Instructions.MmioWrite64(_registers + CommandTail, 0);
            Instructions.MmioWrite64(_registers + EventLog, PhysicalOf(_events) | LengthOfAPage);
            Instructions.MmioWrite64(_registers + EventHead, 0);
            Instructions.MmioWrite64(_registers + EventTail, 0);
            Instructions.MmioWrite64(_registers + ExclusionBase, 0);        // memory that all devices would reach past the tables
            Instructions.MmioWrite64(_registers + ExclusionLimit, 0);
            Instructions.MmioWrite64(_registers + Status, EventsLost | HasEvents);

            // The tunnel, and how its reads pass others and which channel they take, as the firmware knows its links (Table 86).
            var recommended = ((ulong)_flags & 1) << 1 | ((ulong)_flags & 0xE) << 7;
            _control = On | LogsEvents | Snoops | RunsCommands | recommended;
            Instructions.MmioWrite64(_registers + Control, _control);
            return TryWait(CommandsRun, CommandsRun) && TryForgetAll();
        }

        private ulong PhysicalOf(ulong* page) => (ulong)page - _platform->DirectMapOffset;

        // What it may have kept from the firmware's time.
        private bool TryForgetAll()
        {
            for (uint id = 0; id <= 0xFFFF; id++)
            {
                Queue(AmdViFormat.InvalidateEntry(id), 0);
                if (id % (Records / 2) == 0 && !TryFinish())
                    return false;
            }

            // The entries are named one by one all the same: QEMU 10.2.1 looks at an entry again only then.
            if (_forgetsAllAtOnce)
            {
                Queue(AmdViFormat.InvalidateAll, 0);
                return TryFinish();
            }

            for (uint domain = 0; domain <= LastDomain; domain++)
            {
                Queue(AmdViFormat.InvalidatePages(domain), AmdViFormat.InvalidatePagesSecond);
                if (domain % (Records / 2) == 0 && !TryFinish())
                    return false;
            }

            return TryFinish();
        }

        private ulong* EntryOf(uint requesterId) => _devices + (requesterId & 0xFFFF) * AmdViFormat.EntryWords;

        private bool TryWait(ulong mask, ulong wanted)
        {
            for (uint i = 0; i < Polls; i++)
            {
                if ((Instructions.MmioRead64(_registers + Status) & mask) == wanted)
                    return true;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        private bool TryInvalidate(uint requesterId, uint domain)
        {
            Queue(AmdViFormat.InvalidateEntry(requesterId), 0);
            return TryFlush(domain);
        }

        // Runs what is queued, in order, and waits for the write to memory at its end.
        private bool TryFinish()
        {
            _waits++;
            Queue(AmdViFormat.Wait(_statusPhysical), _waits);
            Interlocked.MemoryBarrier();
            Instructions.MmioWrite64(_registers + CommandTail, _tail * 16UL);
            for (uint i = 0; i < Polls; i++)
            {
                if (Volatile.Read(ref *_status) == _waits)
                    return true;
                if ((i & 0xFFF) == 0xFFF && (Instructions.MmioRead64(_registers + Status) & CommandsRun) == 0)
                    return false;       // a command that it did not take
                Instructions.SpinWaitHint();
            }

            return false;
        }

        // Never full: TryFinish comes long before.
        private void Queue(ulong first, ulong second)
        {
            _commands[_tail * 2] = first;
            _commands[_tail * 2 + 1] = second;
            _tail = (_tail + 1) % Records;
        }
    }
}
