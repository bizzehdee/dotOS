using System.Diagnostics;
using DotOS.Abi;
using DotOS.Drivers;
using DotOS.Drivers.Block;
using DotOS.Drivers.Usb.Host;
using DotOS.Drivers.Usb.Xhci;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>Devices as they are sold.</summary>
internal static class UsbSamples
{
    public const byte KeyboardIn = 0x81;
    public const byte StickIn = 0x81;
    public const byte StickOut = 0x02;
    public const byte HubIn = 0x81;

    public static SimulatedUsbDevice Keyboard(uint speed = SimulatedUsbDevice.Full) => new SimulatedUsbDevice(0x0627, 0x0001, speed, speed == SimulatedUsbDevice.High ? 64 : 8)
        .With(3, 1, 1, (KeyboardIn, 3, 8, 10));

    public static SimulatedUsbDevice Stick(uint speed = SimulatedUsbDevice.Super)
    {
        var packet = speed switch { SimulatedUsbDevice.Full => 64, SimulatedUsbDevice.High => 512, _ => 1024 };
        return new SimulatedUsbDevice(0x46F4, 0x0001, speed, speed == SimulatedUsbDevice.Super ? 512 : 64).With(8, 6, 0x50, (StickIn, 2, packet, 0), (StickOut, 2, packet, 0));
    }

    public static SimulatedUsbDevice Hub(uint speed) => new SimulatedUsbDevice(0x0409, 0x55AA, speed, speed switch { SimulatedUsbDevice.Full => 8, SimulatedUsbDevice.High => 64, _ => 512 })
        .With(9, 0, 0, (HubIn, 3, 2, 12));
}

/// <summary>A host for a controller that is never run.</summary>
internal sealed class NoHost(Func<int, DmaBuffer?> allocate) : IUsbHost
{
    public ulong Milliseconds => 0;

    public DmaBuffer? Allocate(int bytes, bool isLow) => allocate(bytes);

    public void Log(string line)
    {
    }

    public void WasReset()
    {
    }

    public void Wake()
    {
    }

    public Status Report(string matchKeys, UsbSession session, out ulong child)
    {
        child = 0;
        return Status.NotImplemented;
    }

    public void Remove(ulong child)
    {
    }
}

/// <summary>An interface that was reported, and Device's way to it: the real server and its messages are in between.</summary>
internal sealed record ReportedInterface(ulong Child, string[] Keys, Endpoint Endpoint, ulong Badge)
{
    public bool IsRemoved { get; set; }
}

/// <summary>A controller's driver at work on a thread of its own, as in its process. At the end the controller must have nothing to complain of.</summary>
internal abstract class RunningController(SimulatedController device, HostMemory memory) : IUsbHost, IDisposable
{
    private readonly UsbServer _server = new();
    private readonly List<string> _lines = [];
    private readonly List<ReportedInterface> _reported = [];
    private Thread _worker = null!;
    private Endpoint _endpoint;
    private Exception? _failure;
    private int _resets;
    private ulong _lastChild;

    protected void Begin(Action run)
    {
        _endpoint = HostIpc.Serve(new UsbInterfaceDispatcher(_server));
        _worker = new Thread(() =>
        {
            try
            {
                run();
            }
            catch (Exception e)
            {
                _failure = e;
            }
        });
        _worker.Start();
    }

    protected abstract void Cancel();

    protected abstract void Stop();

    public List<bool> AskedForLow { get; } = [];

    /// <summary>The pages that it may still have.</summary>
    public int PagesLeft { get; set; } = int.MaxValue;

    /// <summary>No child is taken.</summary>
    public bool IsFull { get; set; }

    public int Resets => _resets;

    public bool HasEnded => !_worker.IsAlive;

    /// <summary>Milliseconds that did not pass.</summary>
    public ulong Skipped { get; set; }

    public ulong Milliseconds => (ulong)Environment.TickCount64 + Skipped;

    public string[] Lines
    {
        get
        {
            lock (_lines)
                return [.. _lines];
        }
    }

    public ReportedInterface[] Reported
    {
        get
        {
            lock (_reported)
                return [.. _reported];
        }
    }

    public DmaBuffer? Allocate(int bytes, bool isLow)
    {
        AskedForLow.Add(isLow);
        if (bytes / DmaPages.PageBytes > PagesLeft)
            return null;
        PagesLeft -= bytes / DmaPages.PageBytes;
        return memory.Allocate(bytes);
    }

    public void Log(string line)
    {
        lock (_lines)
            _lines.Add(line);
    }

    public void WasReset() => _resets++;

    public void Wake() => device.Interrupt.Raise();

    public Status Report(string matchKeys, UsbSession session, out ulong child)
    {
        child = 0;
        if (IsFull)
            return Status.QuotaExceeded;
        child = ++_lastChild;
        var badge = _server.Add(session);
        lock (_reported)
            _reported.Add(new ReportedInterface(child, matchKeys.Split('\n'), HostIpc.WithBadge(_endpoint, badge), badge));
        return Status.Ok;
    }

    public void Remove(ulong child)
    {
        lock (_reported)
        {
            var found = _reported.Single(each => each.Child == child);
            Assert.False(found.IsRemoved);
            found.IsRemoved = true;
            Removed.Add(child);
            _server.Remove(found.Badge);
        }
    }

    /// <summary>In the order in which they went.</summary>
    public List<ulong> Removed { get; } = [];

    /// <summary>The <paramref name="which"/>th interface that is there with this key, once it is.</summary>
    public UsbClient Client(string key, int which = 1) => new(Find(key, which), this);

    public ReportedInterface Find(string key, int which = 1)
    {
        ReportedInterface? found = null;
        Until(() => (found = Reported.Where(each => !each.IsRemoved && each.Keys.Contains(key)).ElementAtOrDefault(which - 1)) is not null, key);
        return found!;
    }

    public void See(string pattern, int count = 1) =>
        Until(() => Lines.Count(line => System.Text.RegularExpressions.Regex.IsMatch(line, $"^{pattern}$")) >= count, pattern);

    public void Until(Func<bool> condition, string what = "it")
    {
        for (var watch = Stopwatch.StartNew(); !condition(); Thread.Sleep(1))
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30) && _failure is null, $"{what} did not happen.\n{_failure}\n{string.Join('\n', Lines)}\n{string.Join('\n', device.Mistakes)}");
    }

    public void Dispose()
    {
        Cancel();
        Wake();
        _worker.Join();
        Stop();
        Assert.Null(_failure);
        Assert.Empty(device.Mistakes);
        Assert.All(Reported, each => Assert.True(each.IsRemoved));
    }
}

/// <summary>The <c>xhci</c> driver.</summary>
internal sealed class RunningXhci : RunningController
{
    private readonly SimulatedXhci _device;
    private readonly XhciController _controller;

    /// <param name="interrupt">When left out, one that takes little time, so that what never comes is soon given up.</param>
    public RunningXhci(SimulatedXhci device, HostMemory memory, Func<ulong, Status>? interrupt = null, bool isPolled = false)
        : base(device, memory)
    {
        _device = device;
        Assert.Equal(Status.Ok, XhciController.Open(device, this, new CompletionWait(isPolled ? null : interrupt ?? Hurried), out var controller));
        _controller = controller!;
        Begin(_controller.Run);
    }

    /// <summary>The machine sleeps and wakes up; <paramref name="meanwhile"/> is what somebody does to it then.</summary>
    public void Sleep(Action? meanwhile = null)
    {
        var isAsleep = false;
        _controller.Sleep(() => Volatile.Write(ref isAsleep, true));
        Until(() => Volatile.Read(ref isAsleep), "sleep");
        _device.LosePower();
        meanwhile?.Invoke();
        _controller.WakeUp();
    }

    protected override void Cancel() => _controller.Cancel();

    protected override void Stop() => _controller.Stop(surprise: false);

    private Status Hurried(ulong milliseconds) => _device.Interrupt.Wait(1);
}

/// <summary>A class driver's side of an interface.</summary>
internal sealed class UsbClient
{
    private readonly Notification _changed = Notification.Create(out _);
    private readonly RunningController _driver;

    public UsbClient(ReportedInterface reported, RunningController driver)
    {
        Reported = reported;
        _driver = driver;
        Usb = new UsbInterfaceProxy(reported.Endpoint);
        Assert.Equal(Status.Ok, Usb.Open(_changed.ForSignalling(out _), 1, out var speed, out var depth, out var bytes));
        (Speed, Depth, DescriptorBytes) = (speed, depth, bytes);
    }

    public ReportedInterface Reported { get; }

    public UsbInterfaceProxy Usb { get; }

    public UsbSpeed Speed { get; }

    public uint Depth { get; }

    public uint DescriptorBytes { get; }

    public ulong Send(byte endpoint, byte[] data)
    {
        Assert.Equal(Status.Ok, Usb.Transfer(endpoint, (uint)data.Length, Memory(data, data.Length), out var transfer));
        return transfer;
    }

    public ulong Receive(byte endpoint, int bytes)
    {
        Assert.Equal(Status.Ok, Usb.Transfer(endpoint, (uint)bytes, Memory([], bytes), out var transfer));
        return transfer;
    }

    public Status Ask(ulong setup, byte[] data, out ulong transfer) =>
        Usb.Request(setup, setup >> 48 == 0 ? default : Memory(data, (int)(setup >> 48)), out transfer);

    /// <summary>The next that ends, waited for.</summary>
    public (ulong Transfer, Status Result, byte[] Data) Next()
    {
        ulong transfer = 0;
        var result = Status.Ok;
        uint moved = 0;
        MemoryObject buffer = default;
        _driver.Until(() => Usb.NextEnded(out transfer, out result, out moved, out buffer) is var status && status != Status.WouldBlock && Accept(status), "the end of a transfer");
        if (!buffer.IsValid)
            return (transfer, result, []);
        var pages = PageBuffer.Open(buffer, out _)!;
        var data = new byte[moved];
        Assert.Equal(Status.Ok, pages.Read(0, data));
        pages.Close();
        return (transfer, result, data);

        static bool Accept(Status status)
        {
            Assert.Equal(Status.Ok, status);
            return true;
        }
    }

    public Status HubResult()
    {
        var result = Status.Ok;
        _driver.Until(() => Usb.HubResult(out result) is var status && status != Status.WouldBlock && (status == Status.Ok || (result = status) == status), "the answer to a hub");
        return result;
    }

    /// <summary>Whether it was signalled since it was last asked.</summary>
    public bool WasSignalled() => _changed.Poll(out _) == Status.Ok;

    public static MemoryObject Memory(byte[] data, int bytes)
    {
        var pages = PageBuffer.Allocate(Math.Max(1, (bytes + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes), out _)!;
        pages.Write(0, data);
        return pages.Detach();
    }
}

/// <summary>What the kernel does with a notification that is sent: the receiver has a copy of its own, and closes that one only.</summary>
internal sealed class CopyingBus(IUsbInterface usb) : IUsbInterface
{
    public Status Open(Notification changed, ulong bits, out UsbSpeed speed, out uint depth, out uint descriptorBytes) =>
        usb.Open(changed.ForSignalling(out _), bits, out speed, out depth, out descriptorBytes);

    public Status ReadDescriptors(uint offset, out byte[] part) => usb.ReadDescriptors(offset, out part);

    public Status Transfer(byte endpoint, uint bytes, MemoryObject buffer, out ulong transfer) => usb.Transfer(endpoint, bytes, buffer, out transfer);

    public Status Request(ulong setup, MemoryObject buffer, out ulong transfer) => usb.Request(setup, buffer, out transfer);

    public Status NextEnded(out ulong transfer, out Status result, out uint moved, out MemoryObject buffer) => usb.NextEnded(out transfer, out result, out moved, out buffer);

    public Status GiveUp(byte endpoint) => usb.GiveUp(endpoint);

    public Status ClearHalt(byte endpoint) => usb.ClearHalt(endpoint);

    public Status SetHub(uint ports, uint thinkTime) => usb.SetHub(ports, thinkTime);

    public Status ReserveAddress(uint port) => usb.ReserveAddress(port);

    public Status AttachPort(uint port, UsbSpeed speed) => usb.AttachPort(port, speed);

    public Status DetachPort(uint port) => usb.DetachPort(port);

    public Status HubResult(out Status result) => usb.HubResult(out result);
}
