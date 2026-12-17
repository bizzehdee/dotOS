using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    // The boot CPU's local APIC (Intel SDM Vol. 3A, "Advanced Programmable Interrupt Controller"), in
    // x2APIC mode through MSRs when the CPU has it, otherwise in xAPIC mode through its MMIO page.
    // Registers are named by their xAPIC offset; x2APIC MSR = 0x800 + offset / 16.
    internal static unsafe class LocalApic
    {
        public const uint RegisterId = 0x020;
        public const uint RegisterTaskPriority = 0x080;
        public const uint RegisterEndOfInterrupt = 0x0B0;
        public const uint RegisterSpuriousVector = 0x0F0;
        public const uint RegisterErrorStatus = 0x280;
        public const uint RegisterLvtTimer = 0x320;
        public const uint RegisterLvtLint0 = 0x350;
        public const uint RegisterLvtLint1 = 0x360;
        public const uint RegisterLvtError = 0x370;
        public const uint RegisterInitialCount = 0x380;
        public const uint RegisterCurrentCount = 0x390;
        public const uint RegisterDivideConfiguration = 0x3E0;

        public const uint LvtMasked = 1u << 16;

        private const uint MsrApicBase = 0x1B;
        private const ulong ApicBaseX2ApicEnable = 1UL << 10;      // EXTD
        private const ulong ApicBaseGlobalEnable = 1UL << 11;      // EN
        private const uint MsrX2ApicFirst = 0x800;
        private const uint SpuriousSoftwareEnable = 1u << 8;
        private const uint LvtDeliveryNmi = 0b100u << 8;
        private const uint LvtActiveLow = 1u << 13;
        private const ulong MmioBytes = 0x1000;

        private static ulong s_mmio;

        public static bool IsX2Apic { get; private set; }

        public static uint Id { get; private set; }

        /// <summary>
        /// Enables the APIC in x2APIC mode when <paramref name="x2Apic"/>, otherwise maps
        /// <paramref name="physicalBase"/> and uses xAPIC mode; then masks every local input, sets the
        /// error vector and turns the APIC on with the spurious vector.
        /// </summary>
        public static void Initialise(bool x2Apic, ulong physicalBase, delegate*<PhysAddr, ulong, VirtAddr> mapDevice)
        {
            var apicBase = Instructions.ReadMsr(MsrApicBase);
            if ((apicBase & ApicBaseGlobalEnable) == 0)
            {
                apicBase |= ApicBaseGlobalEnable;
                Instructions.WriteMsr(MsrApicBase, apicBase);
            }

            // Disabled to x2APIC directly is an invalid transition, hence xAPIC first, above.
            IsX2Apic = x2Apic;
            if (x2Apic)
                Instructions.WriteMsr(MsrApicBase, apicBase | ApicBaseX2ApicEnable);
            else
                s_mmio = mapDevice(new PhysAddr(physicalBase), MmioBytes).Value;

            var id = Read(RegisterId);
            Id = x2Apic ? id : id >> 24;

            Write(RegisterTaskPriority, 0);
            Write(RegisterLvtTimer, LvtMasked);
            Write(RegisterLvtLint0, LvtMasked);
            Write(RegisterLvtLint1, LvtMasked);
            Write(RegisterLvtError, X64Vectors.LocalError);
            ClearErrors();
            Write(RegisterSpuriousVector, SpuriousSoftwareEnable | X64Vectors.Spurious);
        }

        /// <summary>Delivers local input <paramref name="lint"/> (0 or 1) as NMI, edge-triggered as NMI must be.</summary>
        public static void SetNmi(byte lint, bool activeLow)
        {
            var entry = LvtDeliveryNmi | (activeLow ? LvtActiveLow : 0);
            Write(lint == 0 ? RegisterLvtLint0 : RegisterLvtLint1, entry);
        }

        // The ESR latches on a write; x2APIC requires the value written to be 0.
        public static void ClearErrors()
        {
            Write(RegisterErrorStatus, 0);
            Write(RegisterErrorStatus, 0);
        }

        public static void EndOfInterrupt() => Write(RegisterEndOfInterrupt, 0);

        public static uint Read(uint register) => IsX2Apic
            ? (uint)Instructions.ReadMsr(MsrX2ApicFirst + register / 16)
            : Instructions.MmioRead32(s_mmio + register);

        public static void Write(uint register, uint value)
        {
            if (IsX2Apic)
                Instructions.WriteMsr(MsrX2ApicFirst + register / 16, value);
            else
                Instructions.MmioWrite32(s_mmio + register, value);
        }
    }
}
