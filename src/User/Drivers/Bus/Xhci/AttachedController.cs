#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Usb.Host;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>One controller at work (#81): its PCI function, its interrupt, its worker, and what Device was told of behind it.</summary>
    internal sealed class AttachedController : IUsbHost
    {
        private const int RegistersBar = 0;
        private const ulong InterruptBit = 1;
        private const ulong WakeBit = 2;
        private const ulong NanosecondsPerMillisecond = 1_000_000;
        private const ulong BusyPollMilliseconds = 1;
        private const ulong IdlePollMilliseconds = 8;
        private const ulong MostWhileBusy = 100;
        private const ulong AsleepBit = 1;
        private const ulong SleepMilliseconds = 8_000;          // less than Device waits for a driver

        private readonly DeviceContext _device;
        private readonly UsbServer _server;
        private readonly Endpoint _endpoint;
        private readonly Notification _signals;
        private readonly Notification _asleep;
        private readonly PciConfig _config;
        private readonly Dictionary<ulong, ulong> _badges = new Dictionary<ulong, ulong>();    // by child; the worker's
        private Irq? _irq;
        private XhciController? _controller;
        private Thread? _worker;
        private volatile bool _hasEnded;

        private AttachedController(DeviceContext device, UsbServer server, Endpoint endpoint, Notification signals, Notification asleep, PciConfig config)
        {
            _device = device;
            _server = server;
            _endpoint = endpoint;
            _signals = signals;
            _asleep = asleep;
            _config = config;
        }

        public ulong Id => _device.Id;

        public ulong Milliseconds => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond;

        public static Status Start(DeviceContext device, UsbServer server, Endpoint endpoint, out AttachedController? attached)
        {
            attached = null;
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            // Until it is reset it may still have the rings of a driver that was killed, in memory that is somebody else's now (#169).
            config.Disable(PciCommand.BusMaster);
            config.Enable(PciCommand.MemorySpace);
            status = device.MapBar(config, RegistersBar, out var registers);
            if (status != Status.Ok)
                return status;
            var signals = Notification.Create(out status);
            if (status != Status.Ok)
                return status;
            var asleep = Notification.Create(out status);
            if (status != Status.Ok)
            {
                signals.Close();
                return status;
            }

            var made = new AttachedController(device, server, endpoint, signals, asleep, config);
            made._irq = ControllerInterrupt.Open(device, config, registers, RegistersBar, signals, InterruptBit);
            status = XhciController.Open(registers, made, new CompletionWait(made.Wait), out made._controller);
            if (status == Status.Ok)
                made._worker = Thread.Start(made.Run);
            if (made._worker == null)
            {
                made.Close();
                return status == Status.Ok ? Status.QuotaExceeded : status;
            }

            attached = made;
            return Status.Ok;
        }

        /// <summary>Before the machine sleeps (#109). One that does not work needs nothing.</summary>
        public Status Suspend()
        {
            // One that came too late the last time.
            _asleep.Poll(out _);
            var status = Status.Ok;
            _controller!.Sleep(() => _asleep.Signal(AsleepBit));
            if (!_hasEnded)
                status = _asleep.Wait(SleepMilliseconds * NanosecondsPerMillisecond, out _);
            if (status != Status.Ok)
                Resume();
            return status;
        }

        public void Resume() => _controller!.WakeUp();

        private void Run()
        {
            _controller!.Run();
            _hasEnded = true;
            _asleep.Signal(AsleepBit);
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

        public void WasReset() => _config.Enable(PciCommand.BusMaster);

        public void Wake() => _signals.Signal(WakeBit);

        public Status Report(string matchKeys, UsbSession session, out ulong child)
        {
            child = 0;
            var status = _device.ReportChild(matchKeys, out var builder);
            if (status != Status.Ok)
                return status;
            var badge = _server.Add(session);
            status = builder.UsbInterface(_endpoint, badge);
            if (status == Status.Ok)
                status = builder.Commit();
            if (status != Status.Ok)
            {
                _server.Remove(badge);
                _device.RemoveChild(builder.Id, surprise: true);
                return status;
            }

            child = builder.Id;
            _badges[child] = badge;
            return Status.Ok;
        }

        public void Remove(ulong child)
        {
            if (_badges.TryGetValue(child, out var badge))
                _server.Remove(badge);
            _badges.Remove(child);
            _device.RemoveChild(child, surprise: true);
        }

        // Without an interrupt it is looked at again and again: often while something is waited for, which asks for short waits.
        private Status Wait(ulong milliseconds)
        {
            var most = _irq != null ? milliseconds : milliseconds <= MostWhileBusy ? BusyPollMilliseconds : IdlePollMilliseconds;
            var status = _signals.Wait(most * NanosecondsPerMillisecond, out _);
            return _irq == null && status == Status.TimedOut ? Status.Ok : status;
        }

        private void Close()
        {
            _irq?.Close();
            _signals.Close();
            _asleep.Close();
        }
    }
}
