using System;
using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Hardware;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.EduDriver
{
    /// <summary>
    /// A driver for QEMU's edu device (hw/misc/edu.c) through the driver SDK alone (#53). Started by Device (#51) it runs
    /// as an <see cref="IDriver"/> (<see cref="EduInstance"/>). With arguments, its initial handles, from its parent:
    /// 3 edu's configuration page, 4 its BAR0, 5 its DeviceGrant (4 DMA pages, 1 MSI), and on x64 6 the CMOS ports
    /// 0x70-0x71. The first argument picks what it does:
    /// <list type="bullet">
    /// <item><c>drive msi|no-msi</c>: checks the device's registers, an MSI (or its absence), a DMA round trip and the
    /// grant's limits; exits 0 when all hold.</item>
    /// <item><c>outside</c>, <c>misaligned</c>, <c>port-outside</c>: one bad register or port access, which must end the
    /// process before it prints that it carried on.</item>
    /// </list>
    /// </summary>
    [Driver("edu-driver", Version = "0.1.0", Kind = DriverKind.Device)]
    [MatchPci(0x1234, 0x11E8)]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Irq | DriverResources.Dma)]
    internal static class EduDriver
    {
        private const ushort EduVendor = 0x1234;
        private const ushort EduDevice = 0x11E8;
        private const ulong IdRegister = 0x00;
        private const ulong LivenessRegister = 0x04;
        private const ulong FactorialRegister = 0x08;
        private const ulong RaiseRegister = 0x60;
        private const ulong AcknowledgeRegister = 0x64;
        private const ulong DmaSource = 0x80;
        private const ulong DmaDestination = 0x88;
        private const ulong DmaCount = 0x90;
        private const ulong DmaCommand = 0x98;
        private const ulong EduBuffer = 0x40000;
        private const int PageBytes = 4096;
        private const int Pattern = 256;
        private const ulong InterruptMilliseconds = 3000;
        private const ulong QuietMilliseconds = 50;
        // edu's status bit clears before its factorial is in (QEMU 10.2.1), and polling stops its DMA timer: see
        // .learnings/qemu-edu-dma-needs-unpolled-waits.md.
        private const int FactorialLooks = 1000;
        private const int DmaLooks = 10;
        private const ulong DmaLookMilliseconds = 300;

        private static int Main(string[] args)
        {
            // Started by Device (#51), with no arguments: an IDriver for every edu it is given.
            if (args.Length == 0)
                return DriverHost.Run(new EduInstance());

            // Started by kernel-tests' driver-sdk scenario (#53), with a mode and capabilities as initial handles.
            var mode = args[0];
            if (mode == "port-outside")
                return PortOutside();

            var configStatus = MmioRegisterBlock.Map(new MmioRegion(InitialHandles.Get(3)), out var configSpace);
            var barStatus = MmioRegisterBlock.Map(new MmioRegion(InitialHandles.Get(4)), out var bar);
            if (configStatus != Status.Ok || barStatus != Status.Ok)
                return Fail("its registers could not be mapped");

            if (mode == "outside")
            {
                Debug.Print("edu-driver: reading past the end of BAR0");
                bar.Read32(bar.Length);
                Debug.Print("edu-driver: carried on after reading past BAR0");
                return 0;
            }

            if (mode == "misaligned")
            {
                Debug.Print("edu-driver: reading a 32-bit register at offset 2");
                bar.Read32(2);
                Debug.Print("edu-driver: carried on after a misaligned read");
                return 0;
            }

            if (mode != "drive" || args.Length < 2)
                return Fail("bad arguments");
            var config = new PciConfig(configSpace);
            var grant = new DeviceGrant(InitialHandles.Get(5));
            var ok = Identity(config, bar);
            ok &= args[1] == "msi" ? Interrupts(config, bar, grant) : NoMsi(grant);
            ok &= Dma(bar, grant);
            ok &= Ports();
            if (!ok)
                return 1;
            Debug.Print("edu-driver: drove edu through the driver SDK alone");
            return 0;
        }

        private static bool Identity(PciConfig config, RegisterBlock bar)
        {
            var ok = Check(config.VendorId == EduVendor && config.DeviceId == EduDevice && !config.IsGone, "the configuration space is not edu's");
            config.Enable(PciCommand.MemorySpace | PciCommand.BusMaster);
            ok &= Check(config.TryGetBar(0, out var bar0) && !bar0.IsIo && bar0.Address != 0, "BAR0 did not decode as memory");
            ok &= Check((bar.Read32(IdRegister) & 0xFF) == 0xED, "edu's id register is wrong");
            bar.Write32(LivenessRegister, 0x1234_5678);
            ok &= Check(bar.Read32(LivenessRegister) == ~0x1234_5678u, "edu's liveness register did not invert");
            bar.Write32(FactorialRegister, 5);
            for (var i = 0; i < FactorialLooks && bar.Read32(FactorialRegister) != 120; i++)
                Thread.Sleep(1);
            ok &= Check(bar.Read32(FactorialRegister) == 120, "edu's factorial of 5 is not 120");
            if (ok)
                Debug.Print("edu-driver: PciConfig and RegisterBlock reached edu");
            return ok;
        }

        private static bool Interrupts(PciConfig config, RegisterBlock bar, DeviceGrant grant)
        {
            var ok = Check(Irq.FromMsi(grant, out var irq) == Status.Ok && irq.IsMsi, "no MSI from the grant");
            if (!ok)
                return false;
            ok &= Check(config.EnableMsi(irq.MsiAddress, irq.MsiData) == Status.Ok, "edu's MSI capability could not be set");
            config.Enable(PciCommand.InterruptDisable);
            ok &= Check(Irq.FromMsi(grant, out _) == Status.QuotaExceeded, "a second MSI past the grant's one was given");
            ok &= Check(irq.Wait(QuietMilliseconds) == Status.TimedOut, "Irq.Wait did not time out with nothing pending");
            for (var round = 0; round < 3 && ok; round++)
            {
                bar.Write32(RaiseRegister, 1u << round);
                ok &= Check(irq.Wait(InterruptMilliseconds) == Status.Ok, "the MSI did not arrive");
                bar.Write32(AcknowledgeRegister, 1u << round);
                ok &= Check(irq.Acknowledge() == Status.Ok, "Irq.Acknowledge failed");
            }

            if (ok)
                Debug.Print("edu-driver: an MSI from the grant arrived three times, timed out when quiet, and a second was refused");
            return ok;
        }

        private static bool NoMsi(DeviceGrant grant)
        {
            var ok = Check(Irq.FromMsi(grant, out _) == Status.NotImplemented, "an MSI was given where the controller has none");
            if (ok)
                Debug.Print("edu-driver: no MSIs on this interrupt controller, as expected");
            return ok;
        }

        private static bool Dma(RegisterBlock bar, DeviceGrant grant)
        {
            var ok = Check(DmaBuffer.Allocate(grant, 5 * PageBytes, out _) == Status.QuotaExceeded, "DMA memory past the grant's 4 pages was given");
            ok &= Check(DmaBuffer.Allocate(grant, PageBytes, out var buffer) == Status.Ok, "DmaBuffer.Allocate failed");
            if (!ok)
                return false;
            var span = buffer.Span;
            for (var i = 0; i < Pattern; i++)
                span[i] = (byte)(i * 7 + 3);
            ok &= Check(buffer.SyncForDevice(0, Pattern) == Status.Ok, "SyncForDevice failed");
            ok &= RunDma(bar, buffer.PhysicalAddress, EduBuffer, 0);
            ok &= RunDma(bar, EduBuffer, buffer.PhysicalAddress + PageBytes / 2, 2);
            ok &= Check(buffer.SyncForCpu(PageBytes / 2, Pattern) == Status.Ok, "SyncForCpu failed");
            span = buffer.Span;
            for (var i = 0; ok && i < Pattern; i++)
                ok &= Check(span[PageBytes / 2 + i] == (byte)(i * 7 + 3), "the pattern did not come back through DMA");

            // Closed, its pages go back to the grant: all 4 can be had again.
            buffer.Close();
            ok &= Check(DmaBuffer.Allocate(grant, 4 * PageBytes, out var whole) == Status.Ok, "a closed buffer's pages did not go back to the grant");
            whole?.Close();
            if (ok)
                Debug.Print("edu-driver: a DmaBuffer went to edu and back, and the grant's DMA limit held");
            return ok;
        }

        // edu's DMA engine: source, destination, count, then the command (bit 0 start, bit 1 device to RAM).
        private static bool RunDma(RegisterBlock bar, ulong source, ulong destination, uint command)
        {
            bar.Write64(DmaSource, source);
            bar.Write64(DmaDestination, destination);
            bar.Write64(DmaCount, Pattern);
            bar.Write64(DmaCommand, command | 1);
            for (var i = 0; i < DmaLooks; i++)
            {
                Thread.Sleep(DmaLookMilliseconds);
                if ((bar.Read64(DmaCommand) & 1) == 0)
                    break;
            }

            return Check((bar.Read64(DmaCommand) & 1) == 0, "edu's DMA never finished");
        }

        // x64 only: the CMOS ports through a PortRegisterBlock. Elsewhere the parent passes no range.
        private static bool Ports()
        {
            var range = new IoPortRange(InitialHandles.Get(6));
            if (!range.IsValid)
                return true;
            var ok = Check(PortRegisterBlock.Open(range, out var ports) == Status.Ok && ports.Length == 2, "the CMOS ports could not be opened");
            if (!ok)
                return false;
            ports.Write8(0, 0x0A);                          // CMOS status register A
            ok &= Check(ports.Read8(1) != 0xFF, "CMOS status register A read all ones");
            if (ok)
                Debug.Print("edu-driver: a PortRegisterBlock read the CMOS");
            return ok;
        }

        private static int PortOutside()
        {
            if (PortRegisterBlock.Open(new IoPortRange(InitialHandles.Get(6)), out var ports) != Status.Ok)
                return Fail("the CMOS ports could not be opened");
            Debug.Print("edu-driver: reading a port past the range");
            ports.Read8(2);
            Debug.Print("edu-driver: carried on after reading past the port range");
            return 0;
        }

        private static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print("edu-driver: " + failure);
            return condition;
        }

        private static int Fail(string reason)
        {
            Debug.Print("edu-driver: " + reason);
            return 1;
        }
    }
}
