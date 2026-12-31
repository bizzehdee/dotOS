using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    // x64 interrupts (plan §3.2): the MADT names the local APIC, the I/O APICs, ISA overrides and NMI
    // inputs. Device interrupts are GSIs; each one enabled gets a vector of its own from the device
    // range and is routed to the boot CPU.
    internal sealed unsafe class X64Irq : IHalIrq
    {
        private const int MaxIoApics = 8;
        private const int IsaIrqs = 16;
        private const int MaxSavedRoutes = 256;
        private const uint CpuidLeafFeatures = 1;
        private const uint CpuidX2Apic = 1u << 21;     // CPUID.01H:ECX[21]

        private static IoApicTable s_ioApics;
        private static int s_ioApicCount;
        private static IsaTable s_isa;
        private static RouteTable s_routes;            // while the machine sleeps
        private static VectorTable s_vectors;          // vector -> GSI + 1, 0 when free
        private static uint s_inputs;
        private static bool s_legacyPics;
        private static byte* s_madtTable;      // in the direct map, kept for each CPU's NMI entries
        private static uint s_madtLength;

        private X64Irq()
        {
        }

        public static string ControllerName => LocalApic.IsX2Apic ? "x2APIC + IOAPIC" : "xAPIC + IOAPIC";

        public static uint InputCount => s_inputs;

        public static string Notes => s_legacyPics ? "legacy PIC masked" : "";

        public static bool Initialise(PlatformAccess* platform)
        {
            if (!platform->HasAcpi || !platform->Acpi.TryFind(Madt.Signature, out var table, out var length)
                || !Madt.TryRead(table, length, out var madt))
                return false;

            s_legacyPics = madt.HasLegacyPics;
            if (s_legacyPics)
                LegacyPic.RemapAndMask(X64Vectors.LegacyPicFirst);

            ulong lapicAddress = madt.LocalInterruptControllerAddress;
            for (var i = 0; i < IsaIrqs; i++)
            {
                s_isa.Gsi[i] = (uint)i;
                s_isa.Flags[i] = 0;                    // conforms: edge, active high
            }

            var entries = madt.Entries;
            while (entries.TryNext(out var entry))
            {
                if (entry.TryReadLocalApicAddressOverride(out var overridden))
                {
                    lapicAddress = overridden;
                }
                else if (entry.TryReadIoApic(out _, out var address, out var gsiBase) && s_ioApicCount < MaxIoApics)
                {
                    var ioApic = IoApic.Open(platform->MapDevice(new PhysAddr(address), IoApic.MmioBytes).Value, gsiBase);
                    ioApic.MaskAll();
                    s_ioApics.Mmio[s_ioApicCount] = ioApic.Mmio;
                    s_ioApics.GsiBase[s_ioApicCount] = ioApic.GsiBase;
                    s_ioApics.Inputs[s_ioApicCount] = ioApic.Inputs;
                    s_ioApicCount++;
                    s_inputs += ioApic.Inputs;
                }
                else if (entry.TryReadInterruptSourceOverride(out var bus, out var source, out var gsi, out var flags)
                    && bus == 0 && source < IsaIrqs)
                {
                    s_isa.Gsi[source] = gsi;
                    s_isa.Flags[source] = flags.Value;
                }
            }

            if (s_ioApicCount == 0)
                return false;

            CpuidResult features;
            Instructions.Cpuid(CpuidLeafFeatures, 0, &features);
            LocalApic.Initialise((features.Ecx & CpuidX2Apic) != 0, lapicAddress, platform->MapDevice);
            s_madtTable = table;
            s_madtLength = length;
            ApplyNmiEntries(madt);
            return true;
        }

        /// <summary>The GSI, trigger and polarity of ISA IRQ <paramref name="irq"/>, after the MADT's overrides.</summary>
        public static IrqLine IsaLine(int irq)
        {
            var flags = new MpsIntiFlags(s_isa.Flags[irq]);
            return new IrqLine(
                s_isa.Gsi[irq],
                flags.IsLevelTriggered(busDefault: false) ? IrqTrigger.Level : IrqTrigger.Edge,
                flags.IsActiveLow(busDefault: false) ? IrqPolarity.ActiveLow : IrqPolarity.ActiveHigh);
        }

        /// <summary>
        /// The SCI (#66; ACPI 6.x, "SCI_INT" and "Interrupt Source Override Structure"): level-triggered and active low unless an
        /// override of its ISA interrupt says otherwise.
        /// </summary>
        public static bool TryGetEventLine(uint interrupt, out IrqLine line)
        {
            var flags = new MpsIntiFlags(interrupt < IsaIrqs ? s_isa.Flags[interrupt] : (ushort)0);
            line = new IrqLine(interrupt < IsaIrqs ? s_isa.Gsi[interrupt] : interrupt,
                flags.IsLevelTriggered(busDefault: true) ? IrqTrigger.Level : IrqTrigger.Edge,
                flags.IsActiveLow(busDefault: true) ? IrqPolarity.ActiveLow : IrqPolarity.ActiveHigh);
            return true;
        }

        // MSIs (#54) are numbered from MsiBase + their vector, above every GSI; each targets the boot CPU's LAPIC.
        private const uint MsiBase = 0x8000_0000;
        private const ulong MsiAddressBase = 0xFEE0_0000;

        public static bool HasMsi => true;

        public static bool IsMsi(uint number) => number >= MsiBase && number <= MsiBase + X64Vectors.DeviceLast;

        /// <summary>A free device vector as an MSI (Intel SDM vol. 3, 11.11): fixed delivery, edge, physical destination.</summary>
        public static bool TryAllocateMsi(uint deviceId, out uint number, out ulong address, out uint data)
        {
            number = 0;
            address = 0;
            data = 0;
            var destination = LocalApic.Id;
            if (destination > 0xFF)
                return false;       // an xAPIC-format address names 8 bits of APIC id; interrupt remapping would lift this
            for (var vector = X64Vectors.DeviceFirst; vector <= X64Vectors.DeviceLast; vector++)
            {
                if (s_vectors.GsiPlusOne[vector] != 0)
                    continue;
                number = MsiBase + (uint)vector;
                s_vectors.GsiPlusOne[vector] = number + 1;
                address = MsiAddressBase | ((ulong)destination << 12);
                data = (uint)vector;
                return true;
            }

            return false;
        }

        public static void FreeMsi(uint number)
        {
            if (IsMsi(number))
                s_vectors.GsiPlusOne[number - MsiBase] = 0;
        }

        public static bool TryEnable(IrqLine line)
        {
            if (IsMsi(line.Number))
                return s_vectors.GsiPlusOne[line.Number - MsiBase] == line.Number + 1;
            if (!TryFindIoApic(line.Number, out var ioApic))
                return false;

            var vector = VectorOf(line.Number);
            if (vector < 0)
            {
                for (var candidate = X64Vectors.DeviceFirst; candidate <= X64Vectors.DeviceLast && vector < 0; candidate++)
                {
                    if (s_vectors.GsiPlusOne[candidate] == 0)
                        vector = candidate;
                }

                if (vector < 0)
                    return false;
                s_vectors.GsiPlusOne[vector] = line.Number + 1;
            }

            ioApic.Route(line.Number - ioApic.GsiBase, (byte)vector,
                line.Polarity == IrqPolarity.ActiveLow, line.Trigger == IrqTrigger.Level, LocalApic.Id);
            return true;
        }

        public static void Disable(uint number)
        {
            if (IsMsi(number))
                return;         // an MSI cannot be masked at the LAPIC; it is edge-triggered and needs no mask
            if (TryFindIoApic(number, out var ioApic))
                ioApic.Mask(number - ioApic.GsiBase);
        }

        public static InterruptSource Acknowledge(TrapFrame* trapFrame)
        {
            var vector = (int)((X64TrapFrame*)trapFrame)->Vector;
            if (vector == X64Vectors.LocalTimer)
                return new InterruptSource(InterruptKind.Timer, 0);
            if (vector == X64Vectors.Ipi)
                return new InterruptSource(InterruptKind.Ipi, 0);

            if (vector >= X64Vectors.DeviceFirst && vector <= X64Vectors.DeviceLast && s_vectors.GsiPlusOne[vector] != 0)
                return new InterruptSource(InterruptKind.Device, s_vectors.GsiPlusOne[vector] - 1);

            // The LAPIC's own spurious vector takes no EOI, nor does the master PIC's IRQ 7.
            if (vector == X64Vectors.LegacyPicLast)
                LegacyPic.AcknowledgeSpuriousFromSlave();
            else if (vector == X64Vectors.LocalError)
                LocalApic.ClearErrors();
            if (vector != X64Vectors.Spurious && (vector < X64Vectors.LegacyPicFirst || vector > X64Vectors.LegacyPicLast))
                LocalApic.EndOfInterrupt();
            return new InterruptSource(InterruptKind.Spurious, (uint)vector);
        }

        public static void Complete(InterruptSource source) => LocalApic.EndOfInterrupt();

        public static string IpiName => LocalApic.IsX2Apic ? "x2APIC ICR" : "xAPIC ICR";

        // Another CPU (#24): its own APIC, in the boot CPU's mode, with the MADT's NMI entries for it.
        public static void InitialiseCpu()
        {
            LocalApic.InitialiseCpu();
            if (Madt.TryRead(s_madtTable, s_madtLength, out var madt))
                ApplyNmiEntries(madt);
        }

        public static void LeaveCpu() => LocalApic.LeaveCpu();

        /// <summary>Whether <see cref="Save"/> has room for every route.</summary>
        public static bool CanSave => s_inputs <= MaxSavedRoutes;

        /// <summary>Before a sleep (#109), in which the I/O APICs forget where their inputs go.</summary>
        public static void Save()
        {
            var at = 0;
            for (var i = 0; i < s_ioApicCount; i++)
            {
                var ioApic = new IoApic(s_ioApics.Mmio[i], s_ioApics.GsiBase[i], s_ioApics.Inputs[i]);
                for (uint input = 0; input < ioApic.Inputs; input++)
                    s_routes.Entry[at++] = ioApic.ReadEntry(input);
            }
        }

        /// <summary>After it, on the boot CPU.</summary>
        public static void Restore()
        {
            if (s_legacyPics)
                LegacyPic.RemapAndMask(X64Vectors.LegacyPicFirst);
            InitialiseCpu();
            var at = 0;
            for (var i = 0; i < s_ioApicCount; i++)
            {
                var ioApic = new IoApic(s_ioApics.Mmio[i], s_ioApics.GsiBase[i], s_ioApics.Inputs[i]);
                for (uint input = 0; input < ioApic.Inputs; input++)
                    ioApic.WriteEntry(input, s_routes.Entry[at++]);
            }
        }

        public static void SendIpi(ulong apicId) => LocalApic.SendIpi((uint)apicId, X64Vectors.Ipi);

        // NMI entries name a processor by ACPI UID; this CPU's UID comes from its own LAPIC entry.
        private static void ApplyNmiEntries(Madt madt)
        {
            var currentId = LocalApic.CurrentId();
            var cpuUid = MadtEntry.AllProcessors;
            var entries = madt.Entries;
            while (entries.TryNext(out var entry))
            {
                if (entry.TryReadLocalApic(out var apicId, out var uid, out _) && apicId == currentId)
                    cpuUid = uid;
            }

            entries = madt.Entries;
            while (entries.TryNext(out var entry))
            {
                if (entry.TryReadLocalNmi(out var uid, out var flags, out var lint) && lint <= 1
                    && (uid == MadtEntry.AllProcessors || uid == cpuUid))
                    LocalApic.SetNmi(lint, flags.IsActiveLow(busDefault: false));
            }
        }

        private static bool TryFindIoApic(uint gsi, out IoApic ioApic)
        {
            for (var i = 0; i < s_ioApicCount; i++)
            {
                ioApic = new IoApic(s_ioApics.Mmio[i], s_ioApics.GsiBase[i], s_ioApics.Inputs[i]);
                if (ioApic.Covers(gsi))
                    return true;
            }

            ioApic = default;
            return false;
        }

        private static int VectorOf(uint gsi)
        {
            for (var vector = X64Vectors.DeviceFirst; vector <= X64Vectors.DeviceLast; vector++)
            {
                if (s_vectors.GsiPlusOne[vector] == gsi + 1)
                    return vector;
            }

            return -1;
        }

        private struct IoApicTable
        {
            public fixed ulong Mmio[MaxIoApics];
            public fixed uint GsiBase[MaxIoApics];
            public fixed uint Inputs[MaxIoApics];
        }

        private struct IsaTable
        {
            public fixed uint Gsi[IsaIrqs];
            public fixed ushort Flags[IsaIrqs];
        }

        private struct RouteTable
        {
            public fixed ulong Entry[MaxSavedRoutes];
        }

        private struct VectorTable
        {
            public fixed uint GsiPlusOne[256];
        }
    }
}
