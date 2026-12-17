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
        private const ulong CauseSupervisorTimer = 5;
        private const ulong CauseSupervisorExternal = 9;
        private const uint SupervisorExternal = 9;
        private const ulong SieExternal = 1UL << 9;
        private const int MaxContexts = 4096;

        private static Controller s_controller;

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
                    break;
                }

                if (i + 1 == MaxContexts)
                    return false;
            }

            if (Aplic.Sources == 0 && !TryInitialisePlic(platform, tree, hartController))
                return false;

            Instructions.SetInterruptEnable(SieExternal);
            return true;
        }

        public static bool TryEnable(IrqLine line)
        {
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

            if (cause != (CauseInterrupt | CauseSupervisorExternal))
                return new InterruptSource(InterruptKind.Spurious, (uint)cause);

            var source = s_controller switch
            {
                Controller.Plic => Plic.Claim(),
                Controller.AplicDirect => Aplic.ClaimDirect(),
                _ => Imsic.Claim(),                     // the identity is the source number
            };
            return source == 0
                ? new InterruptSource(InterruptKind.Spurious, 0)
                : new InterruptSource(InterruptKind.Device, source);
        }

        public static void Complete(InterruptSource source)
        {
            if (source.Kind != InterruptKind.Device)
                return;
            if (s_controller == Controller.Plic)
                Plic.Complete(source.Number);
            else
                Aplic.Complete(source.Number);
        }

        private static bool TryInitialisePlic(PlatformAccess* platform, FlattenedDeviceTree tree, uint hartController)
        {
            if ((!tree.TryFindCompatible("sifive,plic-1.0.0", out var plic, out var ac, out var sc)
                    && !tree.TryFindCompatible("riscv,plic0", out plic, out ac, out sc))
                || !tree.TryReadReg(plic, 0, ac, sc, out var address, out var size)
                || !tree.TryReadCell(plic, "riscv,ndev", 0, out var sources)
                || !TryFindSupervisorEntry(tree, plic, hartController, out var context))
                return false;

            Remember(tree, plic);
            Plic.Initialise(platform->MapDevice(new PhysAddr(address), size).Value, context, sources);
            s_controller = Controller.Plic;
            return true;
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
    }
}
