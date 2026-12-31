using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Drivers.Usb.Hub;
using DotOS.Interfaces;
using Xunit;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>The hub's driver at work, on a thread of its own.</summary>
internal sealed class RunningHub : IDisposable
{
    private readonly RunningController _bus;
    private readonly SimulatedHub _hub;
    private readonly bool _isRight;
    private readonly UsbLink _link;
    private readonly Thread _worker;
    private readonly List<string> _lines = [];
    private Exception? _failure;

    public RunningHub(RunningController bus, SimulatedHub hub, int which, bool isRight)
    {
        (_bus, _hub, _isRight) = (bus, hub, isRight);
        var usb = new UsbInterfaceProxy(bus.Find("usb-class:09:00:00", which).Endpoint);
        Assert.Equal(Status.Ok, UsbLink.Open(new CopyingBus(usb), () => (ulong)Environment.TickCount64, out var link));
        _link = link!;
        var driver = new UsbHub(_link, line =>
        {
            lock (_lines)
                _lines.Add(line);
        });
        _worker = new Thread(() =>
        {
            try
            {
                driver.Run();
            }
            catch (Exception e)
            {
                _failure = e;
            }
        });
        _worker.Start();
    }

    /// <summary>The machine sleeps, as Device has it done.</summary>
    public void Sleep(Action? meanwhile = null)
    {
        _link.Suspend();
        _bus.Until(() => _link.IsResting, "rest");
        ((RunningXhci)_bus).Sleep(meanwhile);
        _link.Resume();
    }

    public bool HasEnded => !_worker.IsAlive;

    public string[] Lines
    {
        get
        {
            lock (_lines)
                return [.. _lines];
        }
    }

    public void See(string pattern, int count = 1) =>
        _bus.Until(() => Lines.Count(line => System.Text.RegularExpressions.Regex.IsMatch(line, $"^{pattern}$")) >= count, $"{pattern} among [{string.Join("; ", Lines)}]");

    public void Dispose()
    {
        _link.Cancel();
        _worker.Join();
        _link.Close();
        Assert.Null(_failure);
        if (_isRight)
            Assert.Empty(_hub.Mistakes);
    }
}
