using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;

namespace DotKernel.Hal.Arm64
{
    // arm64 interrupts (plan §3.2, §17.2): a GICv3 or GICv2, described by the ACPI MADT (GICD, GICR and
    // the boot CPU's GICC) or by the device tree (arm,gic-v3, or a GICv2 compatible), both built and
    // tested (§21, 2026-12-16), or a Raspberry Pi's own (BroadcomIrq, #130). Device interrupts are SPIs; the generic timer is a PPI.
    internal sealed unsafe class Arm64Irq : IHalIrq
    {
        private const uint SpuriousFirst = 1020;
        private const uint FirstPpi = 16;
        private const ulong MaxRedistributorBytes = 16 * 1024 * 1024;

        private static byte s_version;
        private static bool s_isBroadcom;
        private static bool s_fromAcpi;
        private static ulong s_affinity;
        private static byte s_targets;
        private static uint s_timerIntid;
        private static bool s_timerEdge;
        private static ulong s_redistributorRegion;
        private static ulong s_redistributorPhysical;
        private static MsiController s_msi;
        private static ulong s_redistributorBytes;
        private static ulong s_cpuInterface;
        private static CpuTargets s_cpuTargets;      // GICv2: each CPU's interface bit, by CPU index

        private Arm64Irq()
        {
        }

        public static string ControllerName => s_isBroadcom ? "BCM2836 + BCM2835" : s_version == 2 ? "GICv2" : "GICv3";

        public static uint InputCount => s_isBroadcom ? BroadcomIrq.InputCount : GicDistributor.InterruptLimit - GicDistributor.FirstSpi;

        /// <summary>A Raspberry Pi's controllers, and no GIC.</summary>
        public static bool IsBroadcom => s_isBroadcom;

        public static string Notes => s_msi switch
        {
            MsiController.V2m => s_fromAcpi ? "described by ACPI, MSIs through GICv2m" : "described by the device tree, MSIs through GICv2m",
            MsiController.Its => s_fromAcpi ? "described by ACPI, MSIs through the ITS" : "described by the device tree, MSIs through the ITS",
            _ => s_fromAcpi ? "described by ACPI" : "described by the device tree",
        };

        private enum MsiController
        {
            None,
            V2m,
            Its,
        }

        public static bool Initialise(PlatformAccess* platform)
        {
            ulong distributor, cpuInterface, redistributors, redistributorBytes;
            var mpidr = Instructions.ReadMpidr();
            var found = platform->HasAcpi
                ? TryDescribeFromAcpi(platform, mpidr, out distributor, out s_version, out cpuInterface, out redistributors, out redistributorBytes)
                : TryDescribeFromDeviceTree(platform, out distributor, out s_version, out cpuInterface, out redistributors, out redistributorBytes);
            if (!found)
            {
                // With these comes the watchdog of the same chip, which has to be the kernel's before there are drivers.
                BroadcomWatchdog.Initialise(platform);
                return s_isBroadcom = BroadcomIrq.TryInitialise(platform);
            }

            s_fromAcpi = platform->HasAcpi;
            var distributorMmio = platform->MapDevice(new PhysAddr(distributor), GicDistributor.MmioBytes).Value;
            if (s_version == 0)
                s_version = GicDistributor.ReadVersion(distributorMmio);
            if (s_version == 4)
                s_version = 3;                               // GICv4 is driven as GICv3 here
            if (s_version != 2 && s_version != 3)
                return false;

            s_affinity = mpidr & 0xFF_00FF_FFFF;             // Aff3 (39:32), Aff2, Aff1, Aff0
            if (s_version == 3)
            {
                if (redistributorBytes > MaxRedistributorBytes)
                    redistributorBytes = MaxRedistributorBytes;
                s_redistributorRegion = platform->MapDevice(new PhysAddr(redistributors), redistributorBytes).Value;
                s_redistributorPhysical = redistributors;
                s_redistributorBytes = redistributorBytes;
                GicDistributor.Initialise(distributorMmio, affinityRouting: true);
                if (!TryInitialiseRedistributor(mpidr))
                    return false;
                var own = Instructions.ReadCpuLocal()->Hal[0];
                if (TryFindIts(platform, out var its)
                    && GicIts.TryInitialise(platform, its, own, s_redistributorPhysical + (own - s_redistributorRegion)))
                    s_msi = MsiController.Its;
            }
            else
            {
                GicDistributor.Initialise(distributorMmio, affinityRouting: false);
                s_cpuInterface = platform->MapDevice(new PhysAddr(cpuInterface), GicV2.MmioBytes).Value;
                InitialiseGicV2Cpu();
                s_targets = GicDistributor.OwnTargetMask();
                if (TryFindV2mFrame(platform, out var frame, out var spisGiven, out var first, out var count)
                    && GicV2m.TryInitialise(frame, platform->MapDevice(new PhysAddr(frame), GicV2m.MmioBytes).Value, spisGiven, first, count))
                    s_msi = MsiController.V2m;
            }

            return true;
        }

        public static string IpiName => s_isBroadcom ? "BCM2836 mailbox" : s_version == 3 ? "GICv3 SGI" : "GICv2 SGI";

        // Another CPU (#24): its own redistributor and CPU interface (GICv3), or its banked CPU interface
        // and its own target bit (GICv2). Device interrupts stay routed to the boot CPU.
        public static void InitialiseCpu()
        {
            if (s_isBroadcom)
            {
                BroadcomIrq.InitialiseCpu();
            }
            else if (s_version == 3)
            {
                if (!TryInitialiseRedistributor(Instructions.ReadMpidr()))
                    Instructions.ReadCpuLocal()->Hal[0] = 0;
            }
            else
            {
                InitialiseGicV2Cpu();
            }
        }

        public static void LeaveCpu()
        {
            if (s_isBroadcom)
                BroadcomIrq.LeaveCpu();
            else if (s_version == 3)
                GicV3.LeaveCpu();
            else
                GicV2.LeaveCpu();
        }

        public static void SendIpi(int index, ulong mpidr)
        {
            if (s_isBroadcom)
                BroadcomIrq.SendIpi(mpidr);
            else if (s_version == 3)
                GicV3.SendIpi(mpidr);
            else
                GicDistributor.SendSgi(s_cpuTargets.Mask[index], GicV2.IpiSgi);
        }

        private static bool TryInitialiseRedistributor(ulong mpidr)
        {
            var affinity = mpidr & 0xFF_00FF_FFFF;
            var packed = (uint)((affinity >> 8) & 0xFF00_0000) | (uint)(affinity & 0xFF_FFFF);
            var own = GicV3.FindRedistributor(s_redistributorRegion, s_redistributorBytes, packed);
            if (own == 0)
                return false;
            GicV3.InitialiseCpu(own);
            return true;
        }

        // The CPU interface is banked, and so is the distributor's view of SGIs and PPIs; the target bit is
        // this CPU's, which GICD_SGIR names it by.
        private static void InitialiseGicV2Cpu()
        {
            GicV2.InitialiseCpu(s_cpuInterface);
            GicDistributor.EnablePpiBanked(GicV2.IpiSgi, edge: true);
            s_cpuTargets.Mask[(int)Instructions.ReadCpuLocal()->Index] = GicDistributor.OwnTargetMask();
        }

        /// <summary>Enables the generic timer's PPI; <see cref="Acknowledge"/> then reports it as the timer.</summary>
        public static void EnableTimer(uint intid, bool edge)
        {
            if (s_isBroadcom)
            {
                BroadcomIrq.EnableTimerOnThisCpu();
                return;
            }

            s_timerIntid = intid;
            s_timerEdge = edge;
            EnablePpi(intid, edge);
        }

        /// <summary>Enables the timer's PPI on another CPU, where PPIs are its own (#24).</summary>
        public static void EnableTimerOnThisCpu()
        {
            if (s_isBroadcom)
                BroadcomIrq.EnableTimerOnThisCpu();
            else
                EnablePpi(s_timerIntid, s_timerEdge);
        }

        public static bool TryEnable(IrqLine line)
        {
            var intid = line.Number;
            if (s_isBroadcom)
                return line.Trigger == IrqTrigger.Level && BroadcomIrq.TryEnable(intid);
            if (GicIts.IsMsi(intid))
                return true;                                 // enabled in the configuration table when allocated
            var edge = line.Trigger == IrqTrigger.Edge || GicV2m.IsMsi(intid);
            if (intid >= FirstPpi && intid < GicDistributor.FirstSpi)
            {
                EnablePpi(intid, edge);
                return true;
            }

            if (intid < GicDistributor.FirstSpi || intid >= GicDistributor.InterruptLimit)
                return false;

            GicDistributor.EnableSpi(intid, edge, s_affinity, s_targets);
            return true;
        }

        public static void Disable(uint number)
        {
            if (s_isBroadcom)
            {
                BroadcomIrq.Disable(number);
                return;
            }

            if (GicIts.IsMsi(number))
                return;                                      // edge-triggered, never masked
            if (number >= FirstPpi && number < GicDistributor.FirstSpi && s_version == 3)
                GicV3.DisablePpi(number);
            else
                GicDistributor.Disable(number);
        }

        public static InterruptSource Acknowledge(TrapFrame* frame)
        {
            if (s_isBroadcom)
                return AcknowledgeBroadcom();
            var acknowledged = s_version == 3 ? GicV3.Acknowledge() : GicV2.Acknowledge();
            var intid = s_version == 3 ? acknowledged : acknowledged & 0x3FF;
            if (intid >= SpuriousFirst && intid < SpuriousFirst + 4)
                return new InterruptSource(InterruptKind.Spurious, intid);

            // A GICv2 SGI's end of interrupt echoes the whole IAR, sender included.
            if (intid == GicV3.IpiSgi)
                return new InterruptSource(InterruptKind.Ipi, acknowledged);

            if (intid == s_timerIntid)
            {
                // Level-triggered: it would fire again at once if the tick does not re-arm it.
                Arm64Timer.Silence();
                return new InterruptSource(InterruptKind.Timer, intid);
            }

            return new InterruptSource(InterruptKind.Device, intid);
        }

        private static InterruptSource AcknowledgeBroadcom()
        {
            var number = BroadcomIrq.Acknowledge();
            switch (number)
            {
                case BroadcomIrq.Ipi:
                    return new InterruptSource(InterruptKind.Ipi, number);
                case BroadcomIrq.Spurious:
                    return new InterruptSource(InterruptKind.Spurious, number);
                case BroadcomIrq.Timer:
                    Arm64Timer.Silence();                    // a level, as on the GIC
                    return new InterruptSource(InterruptKind.Timer, number);
                default:
                    return new InterruptSource(InterruptKind.Device, number);
            }
        }

        // MSIs (#54): a GICv2m frame's SPIs on GICv2, the ITS's LPIs on GICv3; neither with neither.
        public static bool HasMsi => s_msi != MsiController.None;

        // ACPI here is hardware-reduced: its events come from devices of their own.
        public static bool TryGetEventLine(uint interrupt, out IrqLine line)
        {
            line = default;
            return false;
        }

        public static bool IsMsi(uint number) => GicV2m.IsMsi(number) || GicIts.IsMsi(number);

        public static bool TryAllocateMsi(uint deviceId, out uint number, out ulong address, out uint data)
        {
            if (s_msi == MsiController.Its)
                return GicIts.TryAllocate(deviceId, out number, out address, out data);
            if (s_msi == MsiController.V2m && GicV2m.TryAllocate(out number, out address))
            {
                data = number;                               // a GICv2m MSI's data is its SPI's INTID
                return true;
            }

            number = 0;
            address = 0;
            data = 0;
            return false;
        }

        public static void FreeMsi(uint number)
        {
            if (GicIts.IsMsi(number))
            {
                GicIts.Free(number);
            }
            else if (GicV2m.IsMsi(number))
            {
                GicDistributor.Disable(number);
                GicV2m.Free(number);
            }
        }

        public static void Complete(InterruptSource source)
        {
            if (s_isBroadcom)
                return;                                      // it is over when the device says so
            if (s_version == 3)
                GicV3.EndOfInterrupt(source.Number);
            else
                GicV2.EndOfInterrupt(source.Number);
        }

        private static void EnablePpi(uint intid, bool edge)
        {
            if (s_version == 3)
                GicV3.EnablePpi(intid, edge);
            else
                GicDistributor.EnablePpiBanked(intid, edge);
        }

        // The GICD entry gives the distributor and version; this CPU's GICC entry (matched by MPIDR) the
        // GICv2 CPU interface and, when no GICR entry exists, its own redistributor.
        private static bool TryDescribeFromAcpi(
            PlatformAccess* platform, ulong mpidr, out ulong distributor, out byte version, out ulong cpuInterface,
            out ulong redistributors, out ulong redistributorBytes)
        {
            distributor = cpuInterface = redistributors = redistributorBytes = 0;
            version = 0;
            if (!platform->Acpi.TryFind(Madt.Signature, out var table, out var length) || !Madt.TryRead(table, length, out var madt))
                return false;

            var entries = madt.Entries;
            while (entries.TryNext(out var entry))
            {
                if (entry.TryReadGicd(out var gicd, out var gicdVersion))
                {
                    distributor = gicd;
                    version = gicdVersion;
                }
                else if (entry.TryReadGicr(out var rangeBase, out var rangeLength) && redistributors == 0)
                {
                    redistributors = rangeBase;
                    redistributorBytes = rangeLength;
                }
                else if (entry.TryReadGicc(out var gicc, out var gicr, out var entryMpidr, out _)
                    && (entryMpidr & 0xFF_00FF_FFFF) == (mpidr & 0xFF_00FF_FFFF))
                {
                    cpuInterface = gicc;
                    if (gicr != 0 && redistributors == 0)
                    {
                        redistributors = gicr;
                        redistributorBytes = GicV3.FrameStrideWithVlpi;
                    }
                }
            }

            return distributor != 0;
        }

        private static bool TryDescribeFromDeviceTree(
            PlatformAccess* platform, out ulong distributor, out byte version, out ulong cpuInterface,
            out ulong redistributors, out ulong redistributorBytes)
        {
            distributor = cpuInterface = redistributors = redistributorBytes = 0;
            version = 0;
            if (!platform->HasDeviceTree)
                return false;

            var tree = platform->DeviceTree;
            if (tree.TryFindCompatible("arm,gic-v3", out var node, out var addressCells, out var sizeCells))
            {
                version = 3;
                return tree.TryReadReg(node, 0, addressCells, sizeCells, out distributor, out _)
                    && tree.TryReadReg(node, 1, addressCells, sizeCells, out redistributors, out redistributorBytes);
            }

            if (tree.TryFindCompatible("arm,cortex-a15-gic", out node, out addressCells, out sizeCells)
                || tree.TryFindCompatible("arm,gic-400", out node, out addressCells, out sizeCells)
                || tree.TryFindCompatible("arm,cortex-a7-gic", out node, out addressCells, out sizeCells))
            {
                version = 2;
                return tree.TryReadReg(node, 0, addressCells, sizeCells, out distributor, out _)
                    && tree.TryReadReg(node, 1, addressCells, sizeCells, out cpuInterface, out _);
            }

            return false;
        }
    

        // The first ITS: ACPI's MADT entry (type 0xF), or an arm,gic-v3-its node.
        private static bool TryFindIts(PlatformAccess* platform, out ulong its)
        {
            its = 0;
            if (platform->HasAcpi)
            {
                if (!platform->Acpi.TryFind(Madt.Signature, out var table, out var length) || !Madt.TryRead(table, length, out var madt))
                    return false;
                var entries = madt.Entries;
                while (entries.TryNext(out var entry))
                {
                    if (entry.TryReadGicIts(out its))
                        return true;
                }

                return false;
            }

            var tree = platform->DeviceTree;
            return platform->HasDeviceTree
                && tree.TryFindCompatible("arm,gic-v3-its", out var node, out var addressCells, out var sizeCells)
                && tree.TryReadReg(node, 0, addressCells, sizeCells, out its, out _);
        }

        // The first GICv2m frame: ACPI's MADT entry (type 0xD), or an arm,gic-v2m-frame node, whose SPIs are named by
        // arm,msi-base-spi and arm,msi-num-spis when both are there.
        private static bool TryFindV2mFrame(PlatformAccess* platform, out ulong frame, out bool spisGiven, out uint first, out uint count)
        {
            frame = 0;
            spisGiven = false;
            first = count = 0;
            if (platform->HasAcpi)
            {
                if (!platform->Acpi.TryFind(Madt.Signature, out var table, out var length) || !Madt.TryRead(table, length, out var madt))
                    return false;
                var entries = madt.Entries;
                while (entries.TryNext(out var entry))
                {
                    if (entry.TryReadGicMsiFrame(out frame, out spisGiven, out var spiCount, out var spiBase))
                    {
                        first = spiBase;
                        count = spiCount;
                        return true;
                    }
                }

                return false;
            }

            var tree = platform->DeviceTree;
            if (!platform->HasDeviceTree
                || !tree.TryFindCompatible("arm,gic-v2m-frame", out var node, out var addressCells, out var sizeCells)
                || !tree.TryReadReg(node, 0, addressCells, sizeCells, out frame, out _))
                return false;
            spisGiven = tree.TryReadCell(node, "arm,msi-base-spi", 0, out first) && tree.TryReadCell(node, "arm,msi-num-spis", 0, out count);
            return true;
        }

        private struct CpuTargets
        {
            public fixed byte Mask[IHalSmp.MaxCpus];
        }
    }
}
