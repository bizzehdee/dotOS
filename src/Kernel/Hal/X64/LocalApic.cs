using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    // Each CPU's local APIC (Intel SDM Vol. 3A, "Advanced Programmable Interrupt Controller"), in
    // x2APIC mode through MSRs when the CPU has it, otherwise in xAPIC mode through its MMIO page.
    // Registers are named by their xAPIC offset; x2APIC MSR = 0x800 + offset / 16.
    internal static unsafe class LocalApic
    {
        public const uint RegisterId = 0x020;
        public const uint RegisterTaskPriority = 0x080;
        public const uint RegisterEndOfInterrupt = 0x0B0;
        public const uint RegisterSpuriousVector = 0x0F0;
        public const uint RegisterErrorStatus = 0x280;
        public const uint RegisterInterruptCommandLow = 0x300;
        public const uint RegisterInterruptCommandHigh = 0x310;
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
        private const uint MsrInterruptCommand = 0x830;           // x2APIC: the ICR as one 64-bit MSR
        private const uint CommandLevelAssert = 1u << 14;          // fixed delivery, physical, edge
        private const uint CommandInit = 0b101u << 8;
        private const uint CommandStart = 0b110u << 8;
        private const uint CommandDeliveryPending = 1u << 12;

        private static ulong s_mmio;

        public static bool IsX2Apic { get; private set; }

        /// <summary>The boot CPU's APIC ID, where device interrupts are routed.</summary>
        public static uint Id { get; private set; }

        /// <summary>
        /// On the boot CPU: in xAPIC mode (<paramref name="x2Apic"/> false) maps <paramref name="physicalBase"/>,
        /// the same physical page on every CPU; then sets this CPU's APIC up (<see cref="InitialiseCpu"/>).
        /// </summary>
        public static void Initialise(bool x2Apic, ulong physicalBase, delegate*<PhysAddr, ulong, VirtAddr> mapDevice)
        {
            IsX2Apic = x2Apic;
            if (!x2Apic)
                s_mmio = mapDevice(new PhysAddr(physicalBase), MmioBytes).Value;
            InitialiseCpu();
            Id = CurrentId();
        }

        /// <summary>
        /// This CPU's APIC, in the mode the boot CPU chose: enabled, every local input masked, the error
        /// vector set, and on with the spurious vector. On the boot CPU from <see cref="Initialise"/>, on every
        /// other as it starts (#24).
        /// </summary>
        public static void InitialiseCpu()
        {
            var apicBase = Instructions.ReadMsr(MsrApicBase);
            if ((apicBase & ApicBaseGlobalEnable) == 0)
            {
                apicBase |= ApicBaseGlobalEnable;
                Instructions.WriteMsr(MsrApicBase, apicBase);
            }

            // Disabled to x2APIC directly is an invalid transition, hence xAPIC first, above.
            if (IsX2Apic && (apicBase & ApicBaseX2ApicEnable) == 0)
                Instructions.WriteMsr(MsrApicBase, apicBase | ApicBaseX2ApicEnable);

            Write(RegisterTaskPriority, 0);
            Write(RegisterLvtTimer, LvtMasked);
            Write(RegisterLvtLint0, LvtMasked);
            Write(RegisterLvtLint1, LvtMasked);
            Write(RegisterLvtError, X64Vectors.LocalError);
            ClearErrors();
            Write(RegisterSpuriousVector, SpuriousSoftwareEnable | X64Vectors.Spurious);
        }

        /// <summary>Off by software: it takes INIT and SIPI, and nothing else reaches the CPU (SDM vol. 3, "Local APIC State After It Has Been Software Disabled").</summary>
        public static void LeaveCpu() => Write(RegisterSpuriousVector, X64Vectors.Spurious);

        /// <summary>This CPU's APIC ID.</summary>
        public static uint CurrentId()
        {
            var id = Read(RegisterId);
            return IsX2Apic ? id : id >> 24;
        }

        /// <summary>
        /// Sends <paramref name="vector"/> to the CPU whose APIC ID is <paramref name="apicId"/>: fixed delivery,
        /// physical destination. The caller has made its earlier stores visible (a locked instruction). In
        /// xAPIC mode the two halves of the ICR are written with interrupts masked and the send is waited for.
        /// </summary>
        public static void SendIpi(uint apicId, byte vector) => Send(apicId, vector);

        /// <summary>Resets the CPU into waiting for <see cref="SendStart"/> (#101).</summary>
        public static void SendInit(uint apicId) => Send(apicId, CommandInit);

        /// <summary>Has a CPU that waits for it begin in real mode at the page with that number, which is below 256.</summary>
        public static void SendStart(uint apicId, byte page) => Send(apicId, CommandStart | page);

        private static void Send(uint apicId, uint command)
        {
            if (IsX2Apic)
            {
                Instructions.WriteMsr(MsrInterruptCommand, ((ulong)apicId << 32) | CommandLevelAssert | command);
                return;
            }

            var state = Instructions.SaveAndDisableInterrupts();
            Write(RegisterInterruptCommandHigh, apicId << 24);
            Write(RegisterInterruptCommandLow, CommandLevelAssert | command);
            while ((Read(RegisterInterruptCommandLow) & CommandDeliveryPending) != 0)
                Instructions.SpinWaitHint();
            if (state != 0)
                Instructions.EnableInterrupts();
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
