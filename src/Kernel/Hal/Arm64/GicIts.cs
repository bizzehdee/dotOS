using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    // The GICv3 Interrupt Translation Service (GIC architecture specification IHI 0069, chapters 5 and 6). A device's MSI
    // is a write of an event id to GITS_TRANSLATER; the ITS takes the device id the bus adds to the write (its PCI
    // requester id) and finds the LPI that event names in the device's interrupt translation table (ITT). The ITS is
    // driven by commands in a queue in memory. Each LPI is enabled and prioritised by one byte of the LPI configuration
    // table, and goes to the boot CPU's redistributor, like every SPI.
    //
    // Every table lives in frames the kernel gives for good: the configuration table, the boot CPU's pending table, the
    // command queue, the ITS's device and collection tables, and one ITT per device, kept for that device id once made.
    // Each table asks for inner-shareable write-back memory; where the GIC reads back non-shareable it is not coherent,
    // so the table becomes non-cacheable to it, and every write the CPU makes to a table is cleaned to memory.
    internal static unsafe class GicIts
    {
        public const ulong MmioBytes = 0x20000;           // the control frame, then the translation frame
        public const uint FirstLpi = 8192;
        public const uint LpiCount = 1024;                // the LPIs handed out: 8192 … 9215

        private const int IdBits = 14;                    // INTIDs below 2^14: room for every LPI handed out
        private const int EventBits = 5;                  // 32 events a device
        private const int MaxDevices = 64;
        private const ulong FrameBytes = 4096;
        private const ulong PropertyFrames = ((1UL << IdBits) - FirstLpi) / FrameBytes;
        private const ulong PendingAlignmentFrames = 16;  // 64 KiB
        private const ulong QueueBytes = FrameBytes;
        private const ulong CommandBytes = 32;
        private const ulong MaxDeviceTableFrames = 16;
        private const ulong MaxTablePages = 256;
        private const int CommandWaitSpins = 10_000_000;

        // ITS registers: GITS_CTLR, TYPER, CBASER, CWRITER, CREADR, BASER0 … 7, and the translation frame's TRANSLATER.
        private const ulong ItsControl = 0x0000;
        private const ulong ItsType = 0x0008;
        private const ulong ItsCommandBase = 0x0080;
        private const ulong ItsCommandWrite = 0x0088;
        private const ulong ItsCommandRead = 0x0090;
        private const ulong ItsTableBase = 0x0100;
        private const ulong ItsTranslater = 0x10040;

        // Redistributor (RD_base) registers: GICR_CTLR, TYPER, PROPBASER, PENDBASER.
        private const ulong RedistributorControl = 0x0000;
        private const ulong RedistributorType = 0x0008;
        private const ulong RedistributorProperties = 0x0070;
        private const ulong RedistributorPending = 0x0078;

        private const uint ControlEnabled = 1;
        private const uint ControlQuiescent = 1u << 31;
        private const ulong TypePhysical = 1;
        private const ulong TypeTargetAddresses = 1UL << 19;     // PTA: a collection names its redistributor by address
        private const ulong RedistributorTypeLpis = 1;
        private const uint ControlEnableLpis = 1;
        private const ulong CommandStalled = 1;
        private const ulong CommandOffsetMask = 0xF_FFE0;

        // Memory attributes. The ITS's registers keep the inner cacheability at bits 61:59; the redistributor's at 9:7.
        private const ulong WriteBack = 7;                       // read- and write-allocate
        private const ulong NonCacheable = 1;
        private const int ItsCacheShift = 59;
        private const int RedistributorCacheShift = 7;
        private const ulong ShareabilityMask = 3UL << 10;
        private const ulong InnerShareable = 1UL << 10;
        private const ulong Valid = 1UL << 63;
        private const ulong PendingZeroed = 1UL << 62;
        private const ulong AddressMask = 0xF_FFFF_FFFF_F000;    // bits 51:12
        private const ulong TargetMask = 0xF_FFFF_FFFF_0000;     // bits 51:16

        private const ulong CommandSync = 0x05;
        private const ulong CommandMapDevice = 0x08;
        private const ulong CommandMapCollection = 0x09;
        private const ulong CommandMapEvent = 0x0A;               // MAPTI
        private const ulong CommandInvalidate = 0x0C;
        private const ulong CommandInvalidateAll = 0x0D;
        private const ulong CommandDiscard = 0x0F;

        private const ulong TableDevices = 1;
        private const ulong TableCollections = 4;
        private const byte LpiEnabled = 1;

        private static ulong s_its;                       // the registers, mapped
        private static bool s_ready;
        private static ulong s_itsPhysical;
        private static ulong s_directMap;
        private static delegate*<ulong, ulong, ulong> s_allocate;
        private static byte* s_properties;
        private static ulong* s_queue;
        private static ulong s_write;
        private static ulong s_target;
        private static uint s_deviceLimit;
        private static State s_state;

        public static bool Available => s_ready;

        public static bool IsMsi(uint intid) => s_ready && intid >= FirstLpi && intid < FirstLpi + LpiCount;

        /// <summary>
        /// Takes the ITS at <paramref name="itsPhysical"/> and turns LPIs on in the boot CPU's redistributor, mapped at
        /// <paramref name="redistributor"/> (physical <paramref name="redistributorPhysical"/>). False, with no MSIs, when
        /// either lacks physical LPIs, LPIs were turned on before the kernel (their tables cannot be replaced), or a table
        /// cannot be had.
        /// </summary>
        public static bool TryInitialise(PlatformAccess* platform, ulong itsPhysical, ulong redistributor, ulong redistributorPhysical)
        {
            s_allocate = platform->AllocateFrames;
            s_directMap = platform->DirectMapOffset;
            var redistributorType = Read64(redistributor + RedistributorType);
            if (s_allocate == null || GicDistributor.LpiIdBits < IdBits || (redistributorType & RedistributorTypeLpis) == 0
                || (Read32(redistributor + RedistributorControl) & ControlEnableLpis) != 0)
                return false;

            var its = platform->MapDevice(new PhysAddr(itsPhysical), MmioBytes).Value;
            var type = Read64(its + ItsType);
            if ((type & TypePhysical) == 0 || !TryTurnOff(its) || !TryEnableLpis(redistributor)
                || !TrySetUpQueue(its) || !TrySetUpTables(its, type))
                return false;

            s_itsPhysical = itsPhysical;
            s_target = (type & TypeTargetAddresses) != 0
                ? redistributorPhysical & TargetMask
                : ((redistributorType >> 8) & 0xFFFF) << 16;    // GICR_TYPER.Processor_Number
            Write32(its + ItsControl, ControlEnabled);
            s_ready = Send(CommandMapCollection, 0, Valid | s_target, 0) && Send(CommandInvalidateAll, 0, 0, 0) && Sync();
            return s_ready;
        }

        /// <summary>
        /// An LPI for event <paramref name="data"/> of the device with requester id <paramref name="deviceId"/>, which
        /// raises it by writing that event id to <paramref name="address"/>.
        /// </summary>
        public static bool TryAllocate(uint deviceId, out uint intid, out ulong address, out uint data)
        {
            intid = 0;
            address = s_itsPhysical + ItsTranslater;
            data = 0;
            if (!s_ready || deviceId >= s_deviceLimit)
                return false;
            var device = FindDevice(deviceId);
            if (device < 0 && (device = TryMakeDevice(deviceId)) < 0)
                return false;
            if (!TryTakeEvent(device, out var eventId))
                return false;
            fixed (ulong* lpis = s_state.Lpis)
            {
                if (!TryTakeBit(lpis, LpiCount, out var index))
                {
                    s_state.Events[device] &= ~(1UL << (int)eventId);
                    return false;
                }

                SetProperty(index, GicDistributor.DefaultPriority | LpiEnabled);
                if (!Send(CommandMapEvent | ((ulong)deviceId << 32), eventId | ((ulong)(FirstLpi + index) << 32), 0, 0)
                    || !Send(CommandInvalidate | ((ulong)deviceId << 32), eventId, 0, 0) || !Sync())
                {
                    SetProperty(index, GicDistributor.DefaultPriority);
                    lpis[index / 64] &= ~(1UL << (int)(index % 64));
                    s_state.Events[device] &= ~(1UL << (int)eventId);
                    return false;
                }

                s_state.LpiDevice[index] = (byte)device;
                s_state.LpiEvent[index] = (byte)eventId;
                intid = FirstLpi + index;
                data = eventId;
                return true;
            }
        }

        /// <summary>Unmaps the event behind <paramref name="intid"/>, dropping anything pending, and frees both.</summary>
        public static void Free(uint intid)
        {
            if (!IsMsi(intid))
                return;
            var index = intid - FirstLpi;
            var device = s_state.LpiDevice[index];
            var eventId = s_state.LpiEvent[index];
            SetProperty(index, GicDistributor.DefaultPriority);
            Send(CommandDiscard | ((ulong)s_state.DeviceIds[device] << 32), eventId, 0, 0);
            Sync();
            s_state.Lpis[index / 64] &= ~(1UL << (int)(index % 64));
            s_state.Events[device] &= ~(1UL << eventId);
        }

        // An ITS left enabled (by firmware) must be quiescent before its tables change.
        private static bool TryTurnOff(ulong its)
        {
            Write32(its + ItsControl, Read32(its + ItsControl) & ~ControlEnabled);
            for (var i = 0; i < CommandWaitSpins; i++)
            {
                if ((Read32(its + ItsControl) & ControlQuiescent) != 0)
                    return true;
            }

            return false;
        }

        // The configuration table holds every LPI disabled at the default priority; the pending table is zero, and says so.
        private static bool TryEnableLpis(ulong redistributor)
        {
            var properties = s_allocate(PropertyFrames, 1);
            var pending = s_allocate(1, PendingAlignmentFrames);
            if (properties == 0 || pending == 0)
                return false;
            s_properties = (byte*)(s_directMap + properties);
            for (ulong i = 0; i < PropertyFrames * FrameBytes; i++)
                s_properties[i] = GicDistributor.DefaultPriority;
            Arm64Cpu.SyncDma((ulong)s_properties, PropertyFrames * FrameBytes, 1);
            Arm64Cpu.SyncDma(s_directMap + pending, FrameBytes, 1);

            SetBase(redistributor + RedistributorProperties, properties | (IdBits - 1), RedistributorCacheShift);
            SetBase(redistributor + RedistributorPending, pending | PendingZeroed, RedistributorCacheShift);
            Write32(redistributor + RedistributorControl, Read32(redistributor + RedistributorControl) | ControlEnableLpis);
            Instructions.DataSynchronizationBarrierSystem();
            return true;
        }

        private static bool TrySetUpQueue(ulong its)
        {
            var queue = s_allocate(QueueBytes / FrameBytes, 1);
            if (queue == 0)
                return false;
            s_queue = (ulong*)(s_directMap + queue);
            s_write = 0;
            SetBase(its + ItsCommandBase, Valid | queue | (QueueBytes / FrameBytes - 1), ItsCacheShift);
            Write64(its + ItsCommandWrite, 0);
            s_its = its;
            return true;
        }

        // GITS_BASER0 … 7 each describe one table the ITS keeps in memory; its type and entry size are fixed. The device
        // table is flat, one entry per device id it covers; the page size is the smallest of 4, 16 and 64 KiB the ITS takes.
        private static bool TrySetUpTables(ulong its, ulong type)
        {
            var devices = false;
            for (ulong n = 0; n < 8; n++)
            {
                var register = its + ItsTableBase + 8 * n;
                var kind = (Read64(register) >> 56) & 7;
                if (kind != TableDevices && kind != TableCollections)
                    continue;
                var entryBytes = ((Read64(register) >> 48) & 0x1F) + 1;
                var deviceBits = (int)((type >> 13) & 0x1F) + 1;
                var wantedFrames = kind == TableCollections ? 1 : TableFrames(deviceBits, entryBytes);
                if (!TryChoosePageSize(register, kind, out var pageSize))
                    return false;
                var pageFrames = 1UL << (int)(2 * pageSize);
                var pages = (wantedFrames + pageFrames - 1) / pageFrames;
                var table = s_allocate(pages * pageFrames, pageFrames);
                if (table == 0)
                    return false;
                SetBase(register, Valid | (kind << 56) | ((entryBytes - 1) << 48) | table | (pageSize << 8) | (pages - 1), ItsCacheShift);
                if (kind == TableDevices)
                {
                    var covered = pages * pageFrames * FrameBytes / entryBytes;
                    s_deviceLimit = (uint)(covered < (1UL << deviceBits) ? covered : 1UL << deviceBits);
                    devices = true;
                }
            }

            return devices;
        }

        private static ulong TableFrames(int deviceBits, ulong entryBytes)
        {
            var bytes = (1UL << deviceBits) * entryBytes;
            var frames = (bytes + FrameBytes - 1) / FrameBytes;
            return frames < MaxDeviceTableFrames ? frames : MaxDeviceTableFrames;
        }

        // The page size field reads back as written only when the ITS supports that size.
        private static bool TryChoosePageSize(ulong register, ulong kind, out ulong pageSize)
        {
            for (pageSize = 0; pageSize < 3; pageSize++)
            {
                Write64(register, (kind << 56) | (pageSize << 8));
                if (((Read64(register) >> 8) & 3) == pageSize)
                    return true;
            }

            return false;
        }

        // Writes a table base register asking for inner-shareable write-back memory; where it reads back non-shareable,
        // the GIC is not coherent, and the table is made non-cacheable to it instead.
        private static void SetBase(ulong register, ulong value, int cacheShift)
        {
            var coherent = value | (WriteBack << cacheShift) | InnerShareable;
            Write64(register, coherent);
            if ((Read64(register) & ShareabilityMask) == 0)
                Write64(register, (value & ~ShareabilityMask) | (NonCacheable << cacheShift));
        }

        private static int FindDevice(uint deviceId)
        {
            for (var i = 0; i < MaxDevices; i++)
            {
                if (s_state.Itts[i] != 0 && s_state.DeviceIds[i] == deviceId)
                    return i;
            }

            return -1;
        }

        private static int TryMakeDevice(uint deviceId)
        {
            for (var i = 0; i < MaxDevices; i++)
            {
                if (s_state.Itts[i] != 0)
                    continue;
                var itt = s_allocate(1, 1);
                if (itt == 0 || !Send(CommandMapDevice | ((ulong)deviceId << 32), EventBits - 1, Valid | (itt & AddressMask), 0) || !Sync())
                    return -1;
                s_state.Itts[i] = itt;
                s_state.DeviceIds[i] = deviceId;
                return i;
            }

            return -1;
        }

        private static bool TryTakeEvent(int device, out uint eventId)
        {
            for (eventId = 0; eventId < 1u << EventBits; eventId++)
            {
                if ((s_state.Events[device] & (1UL << (int)eventId)) == 0)
                {
                    s_state.Events[device] |= 1UL << (int)eventId;
                    return true;
                }
            }

            return false;
        }

        private static bool TryTakeBit(ulong* words, uint count, out uint bit)
        {
            for (bit = 0; bit < count; bit++)
            {
                var mask = 1UL << (int)(bit % 64);
                if ((words[bit / 64] & mask) == 0)
                {
                    words[bit / 64] |= mask;
                    return true;
                }
            }

            return false;
        }

        private static void SetProperty(uint index, byte value)
        {
            s_properties[index] = value;
            Arm64Cpu.SyncDma((ulong)(s_properties + index), 1, 1);
        }

        // One command, then waiting for the ITS to read past it; false when it stalls on an error or never does.
        private static bool Send(ulong word0, ulong word1, ulong word2, ulong word3)
        {
            var slot = s_queue + s_write / sizeof(ulong);
            slot[0] = word0;
            slot[1] = word1;
            slot[2] = word2;
            slot[3] = word3;
            Arm64Cpu.SyncDma((ulong)slot, CommandBytes, 1);
            s_write = (s_write + CommandBytes) % QueueBytes;
            Write64(s_its + ItsCommandWrite, s_write);
            for (var i = 0; i < CommandWaitSpins; i++)
            {
                var read = Read64(s_its + ItsCommandRead);
                if ((read & CommandStalled) != 0)
                    return false;
                if ((read & CommandOffsetMask) == s_write)
                    return true;
            }

            return false;
        }

        private static bool Sync() => Send(CommandSync, 0, s_target, 0);

        private static uint Read32(ulong address) => Instructions.MmioRead32((nuint)address);

        private static void Write32(ulong address, uint value) => Instructions.MmioWrite32((nuint)address, value);

        // The GIC takes a 64-bit register as two 32-bit accesses, low word first.
        private static ulong Read64(ulong address) => Read32(address) | ((ulong)Read32(address + 4) << 32);

        private static void Write64(ulong address, ulong value)
        {
            Write32(address, (uint)value);
            Write32(address + 4, (uint)(value >> 32));
        }

        private struct State
        {
            public fixed uint DeviceIds[MaxDevices];
            public fixed ulong Itts[MaxDevices];          // 0: the slot is free
            public fixed ulong Events[MaxDevices];        // taken event ids, one bit each
            public fixed ulong Lpis[(int)LpiCount / 64];
            public fixed byte LpiDevice[(int)LpiCount];
            public fixed byte LpiEvent[(int)LpiCount];
        }
    }
}
