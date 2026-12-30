using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;

namespace DotKernel.Hal.RiscV64
{
    // riscv64 interrupts (plan §3.2, §17.3), from the device tree: an APLIC domain serving the boot
    // hart's S-mode (direct delivery to its IDC, or MSI delivery to its IMSIC file) wins over a PLIC.
    // Which context, IDC or file is the boot hart's comes from interrupts-extended, whose pairs name the
    // hart's riscv,cpu-intc and the interrupt it raises there: 9, supervisor external. The timer is
    // supervisor timer interrupt 5, from the CPU itself.
    internal sealed unsafe class RiscV64Irq : IHalIrq
    {
        private const ulong CauseInterrupt = 1UL << 63;
        private const ulong CauseSupervisorSoftware = 1;
        private const ulong CauseSupervisorTimer = 5;
        private const ulong CauseSupervisorExternal = 9;
        private const uint SupervisorExternal = 9;
        private const ulong SieSoftware = 1UL << 1;
        private const ulong SieExternal = 1UL << 9;
        private const ulong ImsicPageBytes = 4096;
        private const int MaxContexts = 4096;

        private static Controller s_controller;
        private static PlatformAccess* s_platform;

        // IPIs (#24): an IMSIC identity written into the target hart's S-level file under AIA-MSI, otherwise
        // the SBI IPI extension, which arrives as a supervisor software interrupt.
        private static uint s_ipiIdentity;
        private static uint s_imsicPhandle;
        private static ulong s_imsicFiles;           // the S-level files' region, mapped
        private static ulong s_imsicFileStride;
        private static ulong s_imsicFileCount;
        private static IpiFiles s_ipiFiles;

        // MSIs (#54): identities above the IPI's, up to riscv,num-ids, each delivered to the file of the hart that
        // allocated it, which enabled it there. Numbered from MsiBase + identity.
        private const uint MsiBase = 0x8000_0000;
        private const int MaxIdentities = 2048;
        private static ulong s_imsicFilesPhysical;
        private static uint s_imsicIdentities;
        private static MsiTable s_msis;

        /// <summary>The chosen controller's phandle: devices it serves name it as their interrupt-parent.</summary>
        public static uint ControllerPhandle { get; private set; }

        /// <summary>How many cells a device's interrupts specifier has for the chosen controller.</summary>
        public static uint SpecifierCells { get; private set; }

        private RiscV64Irq()
        {
        }

        private enum Controller
        {
            Plic,
            AplicDirect,
            AplicMsi,
        }

        public static string ControllerName => s_controller switch
        {
            Controller.Plic => "PLIC",
            Controller.AplicDirect => "APLIC",
            _ => "APLIC + IMSIC",
        };

        public static uint InputCount => s_controller == Controller.Plic ? Plic.Sources : Aplic.Sources;

        public static string Notes => s_controller switch
        {
            Controller.Plic => "S-mode context",
            Controller.AplicDirect => "direct delivery",
            _ => "MSI delivery",
        };

        public static bool Initialise(PlatformAccess* platform)
        {
            if (!platform->HasDeviceTree)
                return false;

            s_platform = platform;
            var tree = platform->DeviceTree;
            if (!tree.TryFindCpuNode(RiscV64Cpu.BootHartId, out var cpu)
                || !tree.TryFindChild(cpu, "interrupt-controller", out var intc)
                || !tree.TryReadCell(intc, "phandle", 0, out var hartController))
                return false;

            for (var i = 0; tree.TryFindCompatible("riscv,aplic", i, out var aplic, out var ac, out var sc); i++)
            {
                if (!tree.TryReadReg(aplic, 0, ac, sc, out var address, out var size)
                    || !tree.TryReadCell(aplic, "riscv,num-sources", 0, out var sources))
                    continue;

                Remember(tree, aplic);
                if (TryFindSupervisorEntry(tree, aplic, hartController, out var idc))
                {
                    Aplic.Initialise(platform->MapDevice(new PhysAddr(address), size).Value, sources, msiDelivery: false, idc);
                    s_controller = Controller.AplicDirect;
                    break;
                }

                if (tree.TryReadCell(aplic, "msi-parent", 0, out var imsicPhandle)
                    && tree.TryFindByPhandle(imsicPhandle, out var imsic)
                    && TryFindSupervisorEntry(tree, imsic, hartController, out var file))
                {
                    Imsic.Initialise();
                    Aplic.Initialise(platform->MapDevice(new PhysAddr(address), size).Value, sources, msiDelivery: true, file);
                    s_controller = Controller.AplicMsi;
                    PrepareImsicIpis(platform, tree, imsic, imsicPhandle, sources, ac, sc);
                    break;
                }

                if (i + 1 == MaxContexts)
                    return false;
            }

            if (Aplic.Sources == 0 && !TryInitialisePlic(platform, tree, hartController))
                return false;

            Instructions.SetInterruptEnable(SieExternal);
            InitialiseIpis(RiscV64Cpu.BootHartId);
            return true;
        }

        public static string IpiName => s_ipiIdentity != 0 ? "IMSIC" : "SBI IPI";

        // Another hart (#24): device interrupts stay with the boot hart, so only its IPIs are set up here;
        // under AIA-MSI that means its own S-level IMSIC file.
        public static void InitialiseCpu()
        {
            if (s_ipiIdentity != 0)
            {
                Imsic.Initialise();
                Instructions.SetInterruptEnable(SieExternal);
            }

            InitialiseIpis(Instructions.ReadCpuLocal()->HardwareId);
        }

        public static void LeaveCpu() => Instructions.ClearInterruptEnable(~0UL);

        // The IMSIC is a device: the fence orders the sender's stores (the IPI's reason) before the write that
        // signals it, as the AIA's IPI chapter advises; SBI's ecall is no fence either.
        public static void SendIpi(int index, ulong hartId)
        {
            Instructions.FenceIo();
            if (s_ipiIdentity != 0 && s_ipiFiles.Address[index] != 0)
                Instructions.MmioWrite32((nuint)s_ipiFiles.Address[index], s_ipiIdentity);
            else
                Sbi.SendIpi(hartId);
        }

        private static void InitialiseIpis(ulong hartId)
        {
            if (s_ipiIdentity != 0)
            {
                Imsic.Enable(s_ipiIdentity);
                var index = (int)Instructions.ReadCpuLocal()->Index;
                if (TryFindHartFile(hartId, out var file))
                    s_ipiFiles.Address[index] = s_imsicFiles + file * s_imsicFileStride;
            }

            Instructions.SetInterruptEnable(SieSoftware);
        }

        // Under AIA-MSI the IPI is identity sources + 1, above every device's (which is its source number),
        // within riscv,num-ids. Each hart's S-level file is at the IMSIC's base plus its position in
        // interrupts-extended times 2^(12 + riscv,guest-index-bits); with several groups or regions the SBI
        // IPI is used instead.
        // The IMSIC is the APLIC's sibling under the same bus, so the APLIC's address and size cells apply.
        private static void PrepareImsicIpis(
            PlatformAccess* platform, FlattenedDeviceTree tree, DeviceTreeNode imsic, uint phandle, uint sources, uint addressCells, uint sizeCells)
        {
            if (!tree.TryReadCell(imsic, "riscv,num-ids", 0, out var identities) || sources + 1 > identities
                || tree.TryReadCell(imsic, "riscv,group-index-bits", 0, out var groupBits) && groupBits != 0
                || !tree.TryReadReg(imsic, 0, addressCells, sizeCells, out var address, out var size)
                || tree.TryReadReg(imsic, 1, addressCells, sizeCells, out _, out _))
                return;

            var guestBits = tree.TryReadCell(imsic, "riscv,guest-index-bits", 0, out var bits) ? bits : 0;
            s_imsicFileStride = ImsicPageBytes << (int)guestBits;
            s_imsicFileCount = size / s_imsicFileStride;
            s_imsicFiles = platform->MapDevice(new PhysAddr(address), size).Value;
            s_imsicFilesPhysical = address;
            s_imsicIdentities = identities < MaxIdentities ? identities : MaxIdentities - 1;
            s_imsicPhandle = phandle;
            s_ipiIdentity = sources + 1;
        }

        private static bool TryFindHartFile(ulong hartId, out ulong file)
        {
            file = 0;
            var tree = s_platform->DeviceTree;
            if (!tree.TryFindCpuNode(hartId, out var cpu)
                || !tree.TryFindChild(cpu, "interrupt-controller", out var intc)
                || !tree.TryReadCell(intc, "phandle", 0, out var hartController)
                || !tree.TryFindByPhandle(s_imsicPhandle, out var imsic)
                || !TryFindSupervisorEntry(tree, imsic, hartController, out var entry)
                || entry >= s_imsicFileCount)
                return false;

            file = entry;
            return true;
        }

        public static bool TryEnable(IrqLine line)
        {
            if (IsMsi(line.Number))
                return true;        // enabled in its hart's file when allocated
            var source = line.Number;
            if (source == 0 || source > InputCount)
                return false;

            switch (s_controller)
            {
                case Controller.Plic:
                    Plic.Enable(source);
                    break;
                case Controller.AplicMsi:
                    Imsic.Enable(source);
                    Aplic.Enable(source, line.Trigger == IrqTrigger.Level, line.Polarity == IrqPolarity.ActiveLow);
                    break;
                default:
                    Aplic.Enable(source, line.Trigger == IrqTrigger.Level, line.Polarity == IrqPolarity.ActiveLow);
                    break;
            }

            return true;
        }

        public static void Disable(uint number)
        {
            if (IsMsi(number))
                return;             // edge-triggered, never masked
            if (s_controller == Controller.Plic)
            {
                Plic.Disable(number);
                return;
            }

            Aplic.Disable(number);
            if (s_controller == Controller.AplicMsi)
                Imsic.Disable(number);
        }

        public static InterruptSource Acknowledge(TrapFrame* frame)
        {
            var cause = ((RiscV64TrapFrame*)frame)->Scause;
            if (cause == (CauseInterrupt | CauseSupervisorTimer))
            {
                // STIP stays pending until the compare moves past the count.
                RiscV64Timer.Silence();
                return new InterruptSource(InterruptKind.Timer, 0);
            }

            if (cause == (CauseInterrupt | CauseSupervisorSoftware))
            {
                // SSIP is writable: the receiver clears it before reading the IPI's reason.
                Instructions.ClearInterruptPending(SieSoftware);
                return new InterruptSource(InterruptKind.Ipi, 0);
            }

            if (cause != (CauseInterrupt | CauseSupervisorExternal))
                return new InterruptSource(InterruptKind.Spurious, (uint)cause);

            var source = s_controller switch
            {
                Controller.Plic => Plic.Claim(),
                Controller.AplicDirect => Aplic.ClaimDirect(),
                _ => Imsic.Claim(),                     // the identity is the source number
            };
            if (s_ipiIdentity != 0 && source == s_ipiIdentity && s_controller == Controller.AplicMsi)
                return new InterruptSource(InterruptKind.Ipi, source);
            if (s_controller == Controller.AplicMsi && source > s_ipiIdentity && s_ipiIdentity != 0)
                return new InterruptSource(InterruptKind.Device, MsiBase + source);
            return source == 0
                ? new InterruptSource(InterruptKind.Spurious, 0)
                : new InterruptSource(InterruptKind.Device, source);
        }

        /// <summary>MSIs need the IMSIC (AIA): with the PLIC or direct APLIC delivery there are none.</summary>
        public static bool HasMsi => s_controller == Controller.AplicMsi && s_ipiIdentity != 0;

        // ACPI here is hardware-reduced: its events come from devices of their own.
        public static bool TryGetEventLine(uint interrupt, out IrqLine line)
        {
            line = default;
            return false;
        }

        public static bool IsMsi(uint number) => number > MsiBase + s_ipiIdentity && number < MsiBase + MaxIdentities && s_ipiIdentity != 0;

        /// <summary>
        /// A free identity in the calling hart's S-level IMSIC file (AIA 1.0, "Incoming MSI Controller"): the device writes
        /// the identity to the file's seteipnum_le register, at the file's start.
        /// </summary>
        public static bool TryAllocateMsi(uint deviceId, out uint number, out ulong address, out uint data)
        {
            number = 0;
            address = 0;
            data = 0;
            if (!HasMsi || !TryFindHartFile(Instructions.ReadCpuLocal()->HardwareId, out var file))
                return false;
            for (var identity = s_ipiIdentity + 1; identity <= s_imsicIdentities; identity++)
            {
                if (!TryClaim(identity))
                    continue;
                Imsic.Enable(identity);
                number = MsiBase + identity;
                address = s_imsicFilesPhysical + file * s_imsicFileStride;
                data = identity;
                return true;
            }

            return false;
        }

        public static void FreeMsi(uint number)
        {
            if (!IsMsi(number))
                return;
            var identity = number - MsiBase;
            s_msis.Bits[identity / 64] &= ~(1UL << (int)(identity % 64));
        }

        private static bool TryClaim(uint identity)
        {
            var bit = 1UL << (int)(identity % 64);
            if ((s_msis.Bits[identity / 64] & bit) != 0)
                return false;
            s_msis.Bits[identity / 64] |= bit;
            return true;
        }

        public static void Complete(InterruptSource source)
        {
            if (source.Kind != InterruptKind.Device)
                return;
            if (IsMsi(source.Number))
                return;             // claiming it from the IMSIC completed it
            if (s_controller == Controller.Plic)
                Plic.Complete(source.Number);
            else
                Aplic.Complete(source.Number);
        }

        // A machine can have several PLICs (QEMU's virt gives each NUMA node its own): the one whose
        // interrupts-extended has an S-mode entry for the boot hart is used.
        private static bool TryInitialisePlic(PlatformAccess* platform, FlattenedDeviceTree tree, uint hartController)
        {
            return TryInitialisePlic(platform, tree, hartController, "sifive,plic-1.0.0")
                || TryInitialisePlic(platform, tree, hartController, "riscv,plic0");
        }

        private static bool TryInitialisePlic(PlatformAccess* platform, FlattenedDeviceTree tree, uint hartController, string compatible)
        {
            for (var i = 0; i < MaxContexts && tree.TryFindCompatible(compatible, i, out var plic, out var ac, out var sc); i++)
            {
                if (!tree.TryReadReg(plic, 0, ac, sc, out var address, out var size)
                    || !tree.TryReadCell(plic, "riscv,ndev", 0, out var sources)
                    || !TryFindSupervisorEntry(tree, plic, hartController, out var context))
                    continue;

                Remember(tree, plic);
                Plic.Initialise(platform->MapDevice(new PhysAddr(address), size).Value, context, sources);
                s_controller = Controller.Plic;
                return true;
            }

            return false;
        }

        private static void Remember(FlattenedDeviceTree tree, DeviceTreeNode controller)
        {
            tree.TryReadCell(controller, "phandle", 0, out var phandle);
            ControllerPhandle = phandle;
            SpecifierCells = tree.TryReadCell(controller, "#interrupt-cells", 0, out var cells) ? cells : 1;
        }

        // The position of the pair <hartController 9> in a node's interrupts-extended.
        private static bool TryFindSupervisorEntry(FlattenedDeviceTree tree, DeviceTreeNode node, uint hartController, out uint index)
        {
            for (index = 0; index < MaxContexts; index++)
            {
                if (!tree.TryReadCell(node, "interrupts-extended", (int)(2 * index), out var phandle)
                    || !tree.TryReadCell(node, "interrupts-extended", (int)(2 * index + 1), out var interrupt))
                    return false;
                if (phandle == hartController && interrupt == SupervisorExternal)
                    return true;
            }

            return false;
        }
    

        private struct IpiFiles
        {
            public fixed ulong Address[IHalSmp.MaxCpus];
        }

        private struct MsiTable
        {
            public fixed ulong Bits[MaxIdentities / 64];
        }
    }
}
