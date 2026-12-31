namespace DotKernel.Hal.Arm64
{
    // Decodes the ID_AA64* identification registers into the features the kernel cares about. Field
    // positions and values are from the Arm Architecture Reference Manual (DDI 0487).
    internal static class IdRegisters
    {
        private const uint NotImplemented = 0xF;

        public static Arm64Feature ReadFeatures()
        {
            var features = Arm64Feature.None;

            var pfr0 = Instructions.ReadIdAa64Pfr0();
            if (Field(pfr0, 16) != NotImplemented)
                features |= Arm64Feature.FloatingPoint;
            if (Field(pfr0, 20) != NotImplemented)
                features |= Arm64Feature.AdvancedSimd;

            var pfr1 = Instructions.ReadIdAa64Pfr1();
            if (Field(pfr1, 0) >= 1)
                features |= Arm64Feature.BranchTargetIdentification;

            var isar0 = Instructions.ReadIdAa64Isar0();
            if (Field(isar0, 4) >= 1)
                features |= Arm64Feature.Aes;
            if (Field(isar0, 8) >= 1)
                features |= Arm64Feature.Sha1;
            if (Field(isar0, 12) >= 1)
                features |= Arm64Feature.Sha2;
            if (Field(isar0, 16) >= 1)
                features |= Arm64Feature.Crc32;
            if (Field(isar0, 20) >= 2)
                features |= Arm64Feature.LargeSystemExtensions;
            if (Field(isar0, 60) >= 1)
                features |= Arm64Feature.RandomNumber;

            // APA, API or APA3: addresses can be signed, by any algorithm.
            var isar1 = Instructions.ReadIdAa64Isar1();
            if (Field(isar1, 4) != 0 || Field(isar1, 8) != 0 || Field(Instructions.ReadIdAa64Isar2(), 12) != 0)
                features |= Arm64Feature.PointerAuthentication;

            var mmfr1 = Instructions.ReadIdAa64Mmfr1();
            if (Field(mmfr1, 20) >= 1)
                features |= Arm64Feature.PrivilegedAccessNever;

            // SCTLR.WXN is part of VMSAv8-64 itself.
            return features | Arm64Feature.WriteImpliesExecuteNever;
        }

        // The 4-bit field at bit position `shift`.
        private static uint Field(ulong register, int shift) => (uint)(register >> shift) & 0xF;
    }
}
