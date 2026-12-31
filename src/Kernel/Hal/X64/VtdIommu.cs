using System.Threading;
using DotKernel.Core;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// Intel's VT-d (#73; specification revision 5.20) in legacy mode: a root table with a context table for each bus, second-stage page tables,
    /// and the invalidation queue, whose end is waited for. A device without a context is refused. MSIs do not go through the page tables.
    /// </summary>
    internal sealed unsafe class VtdIommu : IIommu
    {
        private const uint Capability = 0x08;
        private const uint ExtendedCapability = 0x10;
        private const uint GlobalCommand = 0x18;
        private const uint GlobalStatus = 0x1C;
        private const uint RootTable = 0x20;
        private const uint FaultStatus = 0x34;
        private const uint FaultControl = 0x38;
        private const uint FaultData = 0x3C;
        private const uint FaultAddress = 0x40;
        private const uint FaultUpperAddress = 0x44;
        private const uint ProtectedMemory = 0x64;
        private const uint QueueTail = 0x88;
        private const uint QueueAddress = 0x90;

        private const int WidthsShift = 8;              // in Capability: bit 1 for three levels, 2 for four
        private const ulong NeedsWriteBufferFlush = 1UL << 4;
        private const ulong HasProtectedMemory = 3UL << 5;
        private const ulong CachesWhatIsAbsent = 1UL << 7;
        private const ulong IsCoherent = 1;             // in ExtendedCapability
        private const ulong HasQueue = 1UL << 1;

        private const uint Translation = 1U << 31;
        private const uint SetRootTable = 1U << 30;
        private const uint QueuedInvalidation = 1U << 26;
        private const uint InterruptRemapping = 1U << 25;
        private const uint LastingBits = 0x96FF_FFFF;

        private const uint FaultOverflow = 1;
        private const uint QueueErrors = 1U << 4 | 1U << 6;     // a bad descriptor, a time-out
        private const uint FaultMasked = 1U << 31;
        private const uint ProtectedMemoryEnable = 1U << 31;
        private const uint ProtectedMemoryStatus = 1;

        private const uint Descriptors = 256;           // of 16 bytes, in one page
        private const uint Polls = 50_000_000;          // seconds, whatever the machine

        private readonly PlatformAccess* _platform;
        private readonly ulong _registers;
        private readonly Dmar _table;
        private readonly int _index;
        private readonly int _levels;
        private readonly ulong _limit;
        private readonly bool _isCoherent;
        private readonly bool _hasProtectedMemory;
        private readonly ulong _faultRecords;
        private readonly uint _faultCount;
        private ulong* _root;
        private ulong* _queue;
        private uint* _status;
        private ulong _statusPhysical;
        private uint _tail;
        private uint _waits;
        private uint _nextFault;
        private uint _faultData;
        private ulong _faultAddress;
        private bool _reportsFaults;

        [KernelAllocates]
        private VtdIommu(PlatformAccess* platform, ulong registers, in Dmar table, int index, ulong capability, ulong extended)
        {
            _platform = platform;
            _registers = registers;
            _table = table;
            _index = index;
            _levels = LevelsOf(capability);
            var width = (int)(capability >> 16 & 63) + 1;
            var walked = 12 + 9 * _levels;
            _limit = 1UL << (width < walked ? width : walked);
            _isCoherent = (extended & IsCoherent) != 0;
            _hasProtectedMemory = (capability & HasProtectedMemory) != 0;
            _faultRecords = registers + 16 * (capability >> 24 & 0x3FF);
            _faultCount = (uint)(capability >> 40 & 0xFF) + 1;
            LastDomain = (1U << (4 + 2 * (int)(capability & 7))) - 1;
            OpeningNeedsFlush = (capability & (CachesWhatIsAbsent | NeedsWriteBufferFlush)) != 0;
        }

        /// <summary>Turns on the unit of this number, with its registers mapped, refusing everything. Null, with the reason, when it cannot be used.</summary>
        [KernelAllocates]
        public static VtdIommu TryStart(PlatformAccess* platform, ulong registers, ulong registerBytes, in Dmar table, int index, out string problem)
        {
            var capability = Instructions.MmioRead64(registers + Capability);
            var extended = Instructions.MmioRead64(registers + ExtendedCapability);
            var lastFault = 16 * ((capability >> 24 & 0x3FF) + (capability >> 40 & 0xFF) + 1);
            problem = capability is 0 or ulong.MaxValue ? "nothing answers at its address"
                : (extended & HasQueue) == 0 ? "it has no invalidation queue"
                : LevelsOf(capability) == 0 ? "it has no second-stage tables of three or four levels"
                : lastFault > registerBytes ? "its fault records are not in its registers"
                : string.Empty;
            if (problem.Length != 0)
                return null;
            var iommu = new VtdIommu(platform, registers, table, index, capability, extended);
            if (iommu.TryAllocate() && iommu.TryTurnOn())
                return iommu;
            problem = "it does not start";
            return null;
        }

        public string Name => "Intel VT-d";

        public uint LastDomain { get; }

        public bool TranslatesMsis => false;

        public bool OpeningNeedsFlush { get; }

        public bool Covers(uint requesterId) => _table.UnitOf(requesterId) == _index;

        public bool TryCreateTables(in PageTableMemory memory, out PhysAddr root) => PageTableEditor<Vtd48PageTableFormat>.TryCreateRoot(memory, out root);

        public MapResult Map(in PageTableMemory memory, PhysAddr root, PhysAddr page, bool isRegisters) => _levels == 4
            ? IdentityTables<Vtd48PageTableFormat>.Map(memory, root, page, _limit, Cleaner)
            : IdentityTables<Vtd39PageTableFormat>.Map(memory, root, page, _limit, Cleaner);

        public void Unmap(in PageTableMemory memory, PhysAddr root, PhysAddr page)
        {
            if (_levels == 4)
                IdentityTables<Vtd48PageTableFormat>.Unmap(memory, root, page, Cleaner);
            else
                IdentityTables<Vtd39PageTableFormat>.Unmap(memory, root, page, Cleaner);
        }

        public void DestroyTables(in PageTableMemory memory, PhysAddr root)
        {
            if (_levels == 4)
                IdentityTables<Vtd48PageTableFormat>.Destroy(memory, root);
            else
                IdentityTables<Vtd39PageTableFormat>.Destroy(memory, root);
        }

        public bool TryAttach(uint requesterId, PhysAddr root, uint domain)
        {
            if (!TryFindContext(requesterId, create: true, out var context))
                return false;
            context[1] = VtdFormat.ContextHigh(domain, _levels);
            Clean((ulong)(context + 1), sizeof(ulong));
            Interlocked.MemoryBarrier();                // it is whole before it is valid
            Volatile.Write(ref context[0], root.Value | VtdFormat.Present);
            Clean((ulong)context, sizeof(ulong));
            return TryRun(VtdFormat.InvalidateContext(requesterId, domain), VtdFormat.InvalidateDomain(domain));
        }

        public void Detach(uint requesterId)
        {
            if (!TryFindContext(requesterId, create: false, out var context))
                return;
            var domain = VtdFormat.DomainOf(context[1]);
            Volatile.Write(ref context[0], 0);
            Clean((ulong)context, sizeof(ulong));
            // Whether it answers shows at the flush that follows.
            TryRun(VtdFormat.InvalidateContext(requesterId, domain), VtdFormat.InvalidateDomain(domain));
        }

        public bool TryFlush(uint domain) => TryRun(VtdFormat.InvalidateDomain(domain));

        // An MSI of its own, which no page table or remapping applies to.
        public bool TryGetFaultLine(out IrqLine line)
        {
            line = default;
            if (!X64Irq.TryAllocateMsi(0, out var number, out _faultAddress, out _faultData))
                return false;
            line = new IrqLine(number, IrqTrigger.Edge, IrqPolarity.ActiveHigh);
            return true;
        }

        public void ReportFaults()
        {
            _reportsFaults = true;
            Instructions.MmioWrite32(_registers + FaultData, _faultData);
            Instructions.MmioWrite32(_registers + FaultAddress, (uint)_faultAddress);
            Instructions.MmioWrite32(_registers + FaultUpperAddress, (uint)(_faultAddress >> 32));
            Instructions.MmioWrite32(_registers + FaultControl, 0);
        }

        public bool TryRestore()
        {
            if (!TryTurnOn())
                return false;
            if (_reportsFaults)
                ReportFaults();
            return true;
        }

        public bool TryTakeFault(out IommuFault fault)
        {
            fault = default;
            for (uint i = 0; i < _faultCount; i++)
            {
                var record = _faultRecords + 16UL * _nextFault;
                var high = Instructions.MmioRead64(record + 8);
                if (!VtdFormat.TryReadFault(high, out var device, out var reason, out var isWrite))
                {
                    _nextFault = _nextFault + 1 == _faultCount ? 0 : _nextFault + 1;
                    continue;
                }

                fault = new IommuFault(device, Instructions.MmioRead64(record) & ~0xFFFUL, isWrite, reason);
                Instructions.MmioWrite32(record + 12, 1U << 31);        // written 1: free again
                return true;
            }

            // It records nothing more while it says that the records were full.
            if ((Instructions.MmioRead32(_registers + FaultStatus) & FaultOverflow) != 0)
                Instructions.MmioWrite32(_registers + FaultStatus, FaultOverflow);
            return false;
        }

        private static int LevelsOf(ulong capability) => (capability >> WidthsShift & 4) != 0 ? 4 : (capability >> WidthsShift & 2) != 0 ? 3 : 0;

        private delegate*<ulong, ulong, void> Cleaner => _isCoherent ? null : &X64Iommu.Clean;

        // The tables allow nothing yet.
        private bool TryAllocate()
        {
            var root = _platform->AllocateFrames(1, 1);
            var queue = _platform->AllocateFrames(1, 1);
            _statusPhysical = _platform->AllocateFrames(1, 1);
            if (root == 0 || queue == 0 || _statusPhysical == 0)
                return false;
            _root = (ulong*)(_platform->DirectMapOffset + root);
            _queue = (ulong*)(_platform->DirectMapOffset + queue);
            _status = (uint*)(_platform->DirectMapOffset + _statusPhysical);
            X64Iommu.Clean((ulong)_root, 4096);
            return true;
        }

        // Firmware may have left it on, and its interrupt remapping: both off, and then on with the tables that there are.
        private bool TryTurnOn()
        {
            Instructions.MmioWrite32(_registers + FaultControl, FaultMasked);
            if (!TryCommand(Translation, false) || !TryCommand(InterruptRemapping, false) || !TryCommand(QueuedInvalidation, false))
                return false;
            _tail = 0;
            _nextFault = 0;
            Instructions.MmioWrite32(_registers + FaultStatus, Instructions.MmioRead32(_registers + FaultStatus));
            Instructions.MmioWrite64(_registers + QueueTail, 0);
            Instructions.MmioWrite64(_registers + QueueAddress, PhysicalOf(_queue));
            if (!TryCommand(QueuedInvalidation, true))
                return false;
            Instructions.MmioWrite64(_registers + RootTable, PhysicalOf(_root));
            if (!TryCommand(SetRootTable, true) || !TryRun(VtdFormat.InvalidateAllContexts, VtdFormat.InvalidateAllDomains) || !TryCommand(Translation, true))
                return false;

            // Memory that firmware closed to all devices until the system had something better.
            if (!_hasProtectedMemory || (Instructions.MmioRead32(_registers + ProtectedMemory) & ProtectedMemoryStatus) == 0)
                return true;
            Instructions.MmioWrite32(_registers + ProtectedMemory, 0);
            return TryWait(ProtectedMemory, ProtectedMemoryStatus, 0);
        }

        private ulong PhysicalOf(ulong* page) => (ulong)page - _platform->DirectMapOffset;

        // One bit at a time; the status register has the bits as they are.
        private bool TryCommand(uint bit, bool isOn)
        {
            var now = Instructions.MmioRead32(_registers + GlobalStatus) & LastingBits;
            if (!isOn && (now & bit) == 0)
                return true;
            Instructions.MmioWrite32(_registers + GlobalCommand, isOn ? now | bit : now & ~bit);
            return TryWait(GlobalStatus, bit, isOn ? bit : 0);
        }

        private bool TryWait(uint register, uint mask, uint wanted)
        {
            for (uint i = 0; i < Polls; i++)
            {
                if ((Instructions.MmioRead32(_registers + register) & mask) == wanted)
                    return true;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        // Two words of 64 bits; without `create`, only when its table is there.
        private bool TryFindContext(uint requesterId, bool create, out ulong* context)
        {
            context = null;
            var entry = _root + (requesterId >> 8 & 0xFF) * 2;
            if ((*entry & VtdFormat.Present) == 0)
            {
                var table = create ? _platform->AllocateFrames(1, 1) : 0;
                if (table == 0)
                    return false;
                Clean(_platform->DirectMapOffset + table, 4096);
                Interlocked.MemoryBarrier();            // empty before it can be found
                Volatile.Write(ref *entry, table | VtdFormat.Present);
                Clean((ulong)entry, sizeof(ulong));
            }

            context = (ulong*)(_platform->DirectMapOffset + (*entry & ~0xFFFUL)) + (requesterId & 0xFF) * 2;
            return true;
        }

        private void Clean(ulong address, ulong bytes)
        {
            if (!_isCoherent)
                X64Iommu.Clean(address, bytes);
        }

        // Up to two commands, in order, and then a write to memory that is waited for.
        private bool TryRun(ulong first, ulong second = 0)
        {
            Queue(first, 0);
            if (second != 0)
                Queue(second, 0);
            _waits++;
            Queue(VtdFormat.Wait(_waits), _statusPhysical);
            Interlocked.MemoryBarrier();
            Instructions.MmioWrite64(_registers + QueueTail, _tail * 16UL);
            for (uint i = 0; i < Polls; i++)
            {
                if (Volatile.Read(ref *_status) == _waits)
                    return true;
                if ((i & 0xFFF) == 0xFFF && (Instructions.MmioRead32(_registers + FaultStatus) & QueueErrors) != 0)
                    return false;
                Instructions.SpinWaitHint();
            }

            return false;
        }

        private void Queue(ulong low, ulong high)
        {
            _queue[_tail * 2] = low;
            _queue[_tail * 2 + 1] = high;
            _tail = (_tail + 1) % Descriptors;
        }
    }
}
