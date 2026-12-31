using DotOS.Abi;
using DotOS.Drivers.Net;
using DotOS.Drivers.Usb;
using Xunit;

namespace DotOS.Tests.Analyzers.Net;

/// <summary>A USB network card's driver at work, on a thread of its own, and its client.</summary>
internal class RunningUsbCard : IDisposable
{
    private readonly UsbLink _link;
    private readonly NetWorker _worker;
    private readonly Thread _thread;
    private readonly List<string> _lines = [];
    private Exception? _failure;

    public RunningUsbCard(UsbLink link, INetCard card, Func<ulong> milliseconds)
    {
        _link = link;
        Card = card;
        Session = new NetSession(card.Address, card.Mtu, card.Offloads, link.Nudge);
        Client = new NetClient(Session, ownsMemory: false);
        _worker = new NetWorker(card, Session, wait => link.Wait(wait < 20 ? wait : 20) == Status.Ok, true, milliseconds, line =>
        {
            lock (_lines)
                _lines.Add(line);
        });
        _thread = new Thread(() =>
        {
            try
            {
                _worker.Run();
            }
            catch (Exception e)
            {
                _failure = e;
            }
        });
        _thread.Start();
    }

    public INetCard Card { get; }

    public NetSession Session { get; }

    public NetClient Client { get; }

    public bool HasEnded => !_thread.IsAlive;

    public (bool, ulong) Link => Session.GetLink(out var isUp, out var speed) == Status.Ok ? (isUp, speed) : default;

    public string[] Lines
    {
        get
        {
            lock (_lines)
                return [.. _lines];
        }
    }

    public void Dispose()
    {
        _worker.Stop();
        _link.Cancel();
        _thread.Join();
        Client.Dispose();
        _link.Close();
        Assert.Null(_failure);
    }
}
