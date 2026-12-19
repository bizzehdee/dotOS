namespace DotKernel.Hal.Acpi
{
    // One MADT interrupt controller structure, and readers for the types the kernel uses (ACPI spec,
    // "Interrupt Controller Structure Types"). Each reader returns false when the entry has another type
    // or is shorter than its type's layout.
    internal readonly unsafe struct MadtEntry
    {
        public const byte TypeLocalApic = 0;
        public const byte TypeIoApic = 1;
        public const byte TypeInterruptSourceOverride = 2;
        public const byte TypeLocalApicNmi = 4;
        public const byte TypeLocalApicAddressOverride = 5;
        public const byte TypeLocalX2Apic = 9;
        public const byte TypeLocalX2ApicNmi = 0xA;
        public const byte TypeGicCpuInterface = 0xB;
        public const byte TypeGicDistributor = 0xC;
        public const byte TypeGicMsiFrame = 0xD;
        public const byte TypeGicRedistributor = 0xE;
        public const byte TypeGicIts = 0xF;

        /// <summary>The processor UID that means "every processor" in a local APIC NMI entry.</summary>
        public const uint AllProcessors = 0xFFFF_FFFF;

        private const uint LocalApicEnabled = 1;
        private const uint LocalApicOnlineCapable = 2;
        private const uint GiccOnlineCapable = 1u << 3;

        private readonly byte* _data;

        public MadtEntry(byte type, byte length, byte* data)
        {
            Type = type;
            Length = length;
            _data = data;
        }

        public byte Type { get; }

        public byte Length { get; }

        /// <summary>A processor's local APIC (type 0) or local x2APIC (type 9); usable when enabled or online-capable.</summary>
        public bool TryReadLocalApic(out uint apicId, out uint processorUid, out bool usable)
        {
            apicId = processorUid = 0;
            usable = false;
            uint flags;
            if (Type == TypeLocalApic && Length >= 8)
            {
                processorUid = _data[2];
                apicId = _data[3];
                flags = LittleEndian.ReadUInt32(_data + 4);
            }
            else if (Type == TypeLocalX2Apic && Length >= 16)
            {
                apicId = LittleEndian.ReadUInt32(_data + 4);
                flags = LittleEndian.ReadUInt32(_data + 8);
                processorUid = LittleEndian.ReadUInt32(_data + 12);
            }
            else
            {
                return false;
            }

            usable = (flags & (LocalApicEnabled | LocalApicOnlineCapable)) != 0;
            return true;
        }

        public bool TryReadIoApic(out byte id, out uint address, out uint gsiBase)
        {
            var ok = Type == TypeIoApic && Length >= 12;
            id = ok ? _data[2] : (byte)0;
            address = ok ? LittleEndian.ReadUInt32(_data + 4) : 0;
            gsiBase = ok ? LittleEndian.ReadUInt32(_data + 8) : 0;
            return ok;
        }

        /// <summary>An ISA IRQ (bus 0) delivered on another GSI, or with other polarity or trigger.</summary>
        public bool TryReadInterruptSourceOverride(out byte bus, out byte source, out uint gsi, out MpsIntiFlags flags)
        {
            var ok = Type == TypeInterruptSourceOverride && Length >= 10;
            bus = ok ? _data[2] : (byte)0;
            source = ok ? _data[3] : (byte)0;
            gsi = ok ? LittleEndian.ReadUInt32(_data + 4) : 0;
            flags = new MpsIntiFlags(ok ? LittleEndian.ReadUInt16(_data + 8) : (ushort)0);
            return ok;
        }

        /// <summary>
        /// Which local interrupt pin (LINT0 or LINT1) carries NMI, from a local APIC NMI (type 4) or
        /// local x2APIC NMI (type 0xA) entry. <paramref name="processorUid"/> is <see cref="AllProcessors"/>
        /// for every processor (0xFF in a type 4 entry).
        /// </summary>
        public bool TryReadLocalNmi(out uint processorUid, out MpsIntiFlags flags, out byte lint)
        {
            processorUid = 0;
            flags = default;
            lint = 0;
            if (Type == TypeLocalApicNmi && Length >= 6)
            {
                processorUid = _data[2] == 0xFF ? AllProcessors : _data[2];
                flags = new MpsIntiFlags(LittleEndian.ReadUInt16(_data + 3));
                lint = _data[5];
                return true;
            }

            if (Type == TypeLocalX2ApicNmi && Length >= 12)
            {
                flags = new MpsIntiFlags(LittleEndian.ReadUInt16(_data + 2));
                processorUid = LittleEndian.ReadUInt32(_data + 4);
                lint = _data[8];
                return true;
            }

            return false;
        }

        /// <summary>
        /// A GIC CPU interface (GICC, type 0xB): the GICv2 CPU interface's registers, this CPU's GICv3
        /// redistributor (0 when GICR entries describe them) and its MPIDR. Usable when enabled or
        /// online-capable.
        /// </summary>
        public bool TryReadGicc(out ulong cpuInterface, out ulong redistributor, out ulong mpidr, out bool usable)
        {
            var ok = Type == TypeGicCpuInterface && Length >= 76;
            var flags = ok ? LittleEndian.ReadUInt32(_data + 12) : 0;
            cpuInterface = ok ? LittleEndian.ReadUInt64(_data + 32) : 0;
            redistributor = ok ? LittleEndian.ReadUInt64(_data + 60) : 0;
            mpidr = ok ? LittleEndian.ReadUInt64(_data + 68) : 0;
            usable = (flags & (LocalApicEnabled | GiccOnlineCapable)) != 0;
            return ok;
        }

        /// <summary>The GIC distributor (GICD, type 0xC): its registers and the version (0: ask the hardware).</summary>
        public bool TryReadGicd(out ulong distributor, out byte version)
        {
            var ok = Type == TypeGicDistributor && Length >= 21;
            distributor = ok ? LittleEndian.ReadUInt64(_data + 8) : 0;
            version = ok ? _data[20] : (byte)0;
            return ok;
        }

        /// <summary>A GICv3 redistributor discovery range (GICR, type 0xE).</summary>
        public bool TryReadGicr(out ulong rangeBase, out uint rangeLength)
        {
            var ok = Type == TypeGicRedistributor && Length >= 16;
            rangeBase = ok ? LittleEndian.ReadUInt64(_data + 4) : 0;
            rangeLength = ok ? LittleEndian.ReadUInt32(_data + 12) : 0;
            return ok;
        }

        /// <summary>
        /// A GICv2m MSI frame (type 0xD): its registers, and its SPIs when <paramref name="spisGiven"/> (flag bit 0, "SPI
        /// Count/Base Select"); otherwise the frame's MSI_TYPER says.
        /// </summary>
        public bool TryReadGicMsiFrame(out ulong frame, out bool spisGiven, out ushort spiCount, out ushort spiBase)
        {
            var ok = Type == TypeGicMsiFrame && Length >= 24;
            frame = ok ? LittleEndian.ReadUInt64(_data + 8) : 0;
            spisGiven = ok && (LittleEndian.ReadUInt32(_data + 16) & 1) != 0;
            spiCount = ok ? LittleEndian.ReadUInt16(_data + 20) : (ushort)0;
            spiBase = ok ? LittleEndian.ReadUInt16(_data + 22) : (ushort)0;
            return ok;
        }

        /// <summary>A GICv3 Interrupt Translation Service (type 0xF): its registers.</summary>
        public bool TryReadGicIts(out ulong its)
        {
            var ok = Type == TypeGicIts && Length >= 20;
            its = ok ? LittleEndian.ReadUInt64(_data + 8) : 0;
            return ok;
        }

        public bool TryReadLocalApicAddressOverride(out ulong address)
        {
            var ok = Type == TypeLocalApicAddressOverride && Length >= 12;
            address = ok ? LittleEndian.ReadUInt64(_data + 4) : 0;
            return ok;
        }
    }
}
