#nullable enable
using DotOS.Abi;
using DotOS.Drivers.Usb.Host;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Usb.Dwc2
{
    /// <summary>One controller at work (#132): its registers, its interrupt, its worker, and what Device was told of behind it.</summary>
    internal sealed class AttachedController : IUsbHost
    {
        /// <summary>Where a device on the chip's bus sees the memory, past the VideoCore's cache (BCM2835 ARM Peripherals, §1.2.3).</summary>
        private const ulong MemoryOnTheBus = 0xC000_0000;

        private const ulong InterruptBit = 1;
        private const ulong WakeBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly DeviceContext _device;
        private readonly Notification _signals;
        private readonly Irq _irq;
        private readonly UsbChildren _children;
        private Dwc2Controller? _controller;
        private Thread? _worker;

        private AttachedController(DeviceContext device, UsbServer server, Endpoint endpoint, Notification signals, Irq irq)
        {
            _device = device;
            _signals = signals;
            _irq = irq;
            _children = new UsbChildren(device, server, endpoint);
        }

        public ulong Id => _device.Id;

        public ulong Milliseconds => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond;

        public static Status Start(DeviceContext device, UsbServer server, Endpoint endpoint, out AttachedController? attached)
        {
            attached = null;
            var status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            var signals = Notification.Create(out status);
            if (status != Status.Ok)
                return status;
            status = device.LineInterrupt(0, signals, InterruptBit, out var irq);
            if (status != Status.Ok)
            {
                signals.Close();
                return status;
            }

            var made = new AttachedController(device, server, endpoint, signals, irq);
            status = Dwc2Controller.Open(registers, made, made.Wait, MemoryOnTheBus, out made._controller);
            if (status == Status.Ok)
                made._worker = Thread.Start(made._controller!.Run);
            if (made._worker == null)
            {
                made.Close();
                return status == Status.Ok ? Status.QuotaExceeded : status;
            }

            attached = made;
            return Status.Ok;
        }

        public void Stop(bool surprise)
        {
            _controller!.Cancel();
            Wake();
            _worker!.Join();
            _controller.Stop(surprise);
            Close();
        }

        public DmaBuffer? Allocate(int bytes, bool isLow) => _device.AllocateDma(bytes, out var buffer, isLow) == Status.Ok ? buffer : null;

        public void Log(string line) => Debug.Print("device " + Id + ": " + line);

        public void WasReset()
        {
        }

        public void Wake() => _signals.Signal(WakeBit);

        public Status Report(string matchKeys, UsbSession session, out ulong child) => _children.Report(matchKeys, session, out child);

        public void Remove(ulong child) => _children.Remove(child);

        // The controller was looked at since the last time. If it still has something to say, the line rises again at once.
        private Status Wait(ulong milliseconds)
        {
            _irq.Acknowledge();
            return _signals.Wait(milliseconds * NanosecondsPerMillisecond, out _);
        }

        private void Close()
        {
            _irq.Close();
            _signals.Close();
        }
    }
}
