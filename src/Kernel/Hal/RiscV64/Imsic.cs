namespace DotKernel.Hal.RiscV64
{
    // The boot hart's supervisor-level IMSIC interrupt file (AIA 1.0, "Incoming MSI Controller"), through
    // its CSRs: siselect picks a register, sireg reads or writes it, stopei claims.
    internal static class Imsic
    {
        private const ulong SelectDelivery = 0x70;
        private const ulong SelectThreshold = 0x72;
        private const ulong SelectEnableFirst = 0xC0;          // eie0; on RV64 only the even ones exist
        private const int IdentityShift = 16;
        private const ulong IdentityMask = 0x7FF;

        public static void Initialise()
        {
            Instructions.ImsicWrite(SelectThreshold, 0);       // nothing blocked
            Instructions.ImsicWrite(SelectDelivery, 1);
        }

        public static void Enable(uint identity) => Instructions.ImsicSetBits(EnableRegister(identity), 1UL << (int)(identity % 64));

        public static void Disable(uint identity) => Instructions.ImsicClearBits(EnableRegister(identity), 1UL << (int)(identity % 64));

        /// <summary>The highest-priority pending identity, now claimed; 0 when none.</summary>
        public static uint Claim() => (uint)((Instructions.ImsicClaim() >> IdentityShift) & IdentityMask);

        // eie register k covers identities 64k/2 … : on RV64 each even-numbered register holds 64.
        private static ulong EnableRegister(uint identity) => SelectEnableFirst + 2 * (identity / 64);
    }
}
