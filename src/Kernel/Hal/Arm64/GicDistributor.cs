namespace DotKernel.Hal.Arm64
{
    // The GIC distributor (GIC architecture specification, GICv2 IHI 0048B and GICv3 IHI 0069): shared
    // peripheral interrupts (SPIs, INTID 32 and up). Every SPI is masked and given one priority at start,
    // and on GICv3 put in Group 1; enabling one sets its trigger and routes it to the boot CPU.
    internal static class GicDistributor
    {
        public const ulong MmioBytes = 0x10000;
        public const uint FirstSpi = 32;
        public const byte DefaultPriority = 0xA0;

        private const ulong RegisterControl = 0x000;
        private const ulong RegisterType = 0x004;
        private const ulong RegisterGroup = 0x080;
        private const ulong RegisterSetEnable = 0x100;
        private const ulong RegisterClearEnable = 0x180;
        private const ulong RegisterPriority = 0x400;
        private const ulong RegisterTargets = 0x800;
        private const ulong RegisterConfiguration = 0xC00;
        private const ulong RegisterSoftwareInterrupt = 0xF00;
        private const ulong RegisterRoute = 0x6000;
        private const ulong RegisterPeripheralId2 = 0xFFE8;
        private const uint ControlEnableGroup0 = 1u << 0;
        private const uint ControlEnableGroup1 = 1u << 1;
        private const uint ControlAffinityRouting = 1u << 4;
        private const uint ControlWritePending = 1u << 31;
        private const uint TypeLpis = 1u << 17;

        private static ulong s_mmio;
        private static bool s_affinityRouting;

        /// <summary>One past the highest SPI INTID the distributor implements.</summary>
        public static uint InterruptLimit { get; private set; }

        /// <summary>How many INTID bits the distributor has when it supports LPIs (GICD_TYPER.LPIS, IDbits); 0 when not.</summary>
        public static int LpiIdBits { get; private set; }

        /// <summary>The architecture version from GICD_PIDR2 (2, 3 or 4), when the firmware does not say.</summary>
        public static byte ReadVersion(ulong mmio) => (byte)((Instructions.MmioRead32((nuint)(mmio + RegisterPeripheralId2)) >> 4) & 0xF);

        /// <summary>
        /// Disables the distributor, masks every SPI and puts it in Group 1 at the default priority, then
        /// enables it with affinity routing (GICv3) or without (GICv2).
        /// </summary>
        public static void Initialise(ulong mmio, bool affinityRouting)
        {
            s_mmio = mmio;
            s_affinityRouting = affinityRouting;
            Write(RegisterControl, 0);
            WaitForWrites();

            var type = Read(RegisterType);
            LpiIdBits = affinityRouting && (type & TypeLpis) != 0 ? (int)((type >> 19) & 0x1F) + 1 : 0;
            var lines = (type & 0x1F) + 1;
            InterruptLimit = 32 * lines;
            if (InterruptLimit > 1020)
                InterruptLimit = 1020;
            for (var group = 1u; group < lines; group++)
            {
                Write(RegisterClearEnable + 4 * group, 0xFFFF_FFFF);

                // GICv3 needs Group 1 for Non-secure IRQs. GICv2 keeps the reset Group 0: without the
                // Security Extensions, as on QEMU, IAR reads 1022 for a Group 1 interrupt unless AckCtl is
                // set, so it would never be acknowledged; with them, Non-secure code cannot change groups
                // (.learnings/gicv2-group-1-reads-as-spurious.md).
                if (affinityRouting)
                    Write(RegisterGroup + 4 * group, 0xFFFF_FFFF);
            }

            for (var intid = FirstSpi; intid < InterruptLimit; intid += 4)
                Write(RegisterPriority + intid, 0x0101_0101u * DefaultPriority);

            WaitForWrites();
            Write(RegisterControl, ControlEnableGroup1 | (affinityRouting ? ControlAffinityRouting : ControlEnableGroup0));
            WaitForWrites();
        }

        /// <summary>
        /// Sets the SPI's trigger, routes it to the CPU with <paramref name="affinity"/> (GICv3) or the
        /// CPU-interface mask <paramref name="targets"/> (GICv2), and enables it.
        /// </summary>
        public static void EnableSpi(uint intid, bool edge, ulong affinity, byte targets)
        {
            var configuration = RegisterConfiguration + 4 * (intid / 16);
            var bit = 1u << (int)(2 * (intid % 16) + 1);
            var value = Read(configuration);
            Write(configuration, edge ? value | bit : value & ~bit);

            if (s_affinityRouting)
            {
                Write(RegisterRoute + 8 * intid, (uint)affinity);
                Write(RegisterRoute + 8 * intid + 4, (uint)(affinity >> 32));
            }
            else
            {
                var targetsRegister = RegisterTargets + (intid & ~3u);
                var shift = (int)(8 * (intid % 4));
                Write(targetsRegister, (Read(targetsRegister) & ~(0xFFu << shift)) | ((uint)targets << shift));
            }

            Write(RegisterSetEnable + 4 * (intid / 32), 1u << (int)(intid % 32));
        }

        public static void Disable(uint intid)
        {
            Write(RegisterClearEnable + 4 * (intid / 32), 1u << (int)(intid % 32));
            WaitForWrites();
        }

        /// <summary>
        /// GICv2: sends SGI <paramref name="intid"/> to the CPU interfaces in <paramref name="targets"/> through
        /// GICD_SGIR (TargetListFilter 0, CPUTargetList in 23:16). Earlier stores are made visible first.
        /// </summary>
        public static void SendSgi(byte targets, uint intid)
        {
            Instructions.DataSynchronizationBarrier();
            Write(RegisterSoftwareInterrupt, ((uint)targets << 16) | intid);
        }

        /// <summary>GICv2: this CPU's own bit in ITARGETSR (the read-only bytes for INTIDs 0-31 are banked).</summary>
        public static byte OwnTargetMask() => (byte)Read(RegisterTargets);

        // GICv2 PPIs are banked in the distributor; GICv3 keeps them in the redistributor.
        public static void EnablePpiBanked(uint intid, bool edge)
        {
            var bit = 1u << (int)(2 * (intid % 16) + 1);
            var value = Read(RegisterConfiguration + 4);
            Write(RegisterConfiguration + 4, edge ? value | bit : value & ~bit);
            Write(RegisterSetEnable, 1u << (int)intid);
        }

        // GICv3 sets RWP while a change to CTLR or an ICENABLER is still taking effect; GICv2 reads it as 0.
        private static void WaitForWrites()
        {
            while (s_affinityRouting && (Read(RegisterControl) & ControlWritePending) != 0)
            {
            }
        }

        private static uint Read(ulong register) => Instructions.MmioRead32((nuint)(s_mmio + register));

        private static void Write(ulong register, uint value) => Instructions.MmioWrite32((nuint)(s_mmio + register), value);
    }
}
