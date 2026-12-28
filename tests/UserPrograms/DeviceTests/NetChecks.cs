using System;
using DotKernel.Abi;
using DotKernel.Drivers.Net;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.DeviceTests
{
    /// <summary>
    /// The drivers of network cards on QEMU's devices (#87). Initial handles: 3 Device (admin), 4 Device (Network), 5 Device (no role). At the other
    /// end of each card's cable is the host (NetCardTests), which sends every frame back with its addresses exchanged and the bytes behind
    /// its header inverted. So a frame that comes back right went right both ways.
    /// </summary>
    internal static class NetChecks
    {
        private const int HeaderBytes = NetBatch.EthernetHeaderBytes;
        private const int BatchPages = INetDevice.MaxBatchBytes / PageBuffer.PageBytes;
        private const int Window = 64;                      // frames on their way
        private const ulong WaitNanoseconds = 10_000_000_000;
        private const ulong Bit = 1;

        private static readonly string[] s_drivers = { "virtio-net", "e1000e", "usb-net" };

        public static int Run(DeviceManagerProxy admin)
        {
            var network = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var plain = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            var ok = Program.Check(plain.NextPublished(0, out _, out _, out _, out _) == Status.MissingRights && network.List(0, out _, out _, out _, out _) == Status.MissingRights,
                "the Network role has too many rights, or others have it");
            foreach (var driver in s_drivers)
            {
                ulong publication = 0;
                var name = string.Empty;
                ok = ok && Works(network, driver, 0, out publication, out name)
                    && Program.Check(plain.OpenSession(name, out _) == Status.MissingRights && admin.OpenSession(name, out _) == Status.MissingRights, "anybody gets a session to " + name);
                ok = ok && Program.Check(admin.Kill(driver) == Status.Ok, driver + " could not be killed") && Works(network, driver, publication, out publication, out _);
                ok = ok && Program.Check(admin.Reload(driver) == Status.Ok, driver + " could not be reloaded") && Works(network, driver, publication, out publication, out _);
                if (!ok)
                    return 1;
                // The host reads this, and has the card taken out and put back.
                Debug.Print(driver + ": every frame came back, also after it was killed and reloaded");
                ok = Program.Check(Program.Eventually(() => Find(network, driver, 0, out _) == null), "the card of " + driver + " did not go");
                Debug.Print(driver + ": the card is gone");
                ok = ok && Works(network, driver, publication, out _, out _);
                Debug.Print(driver + ": the card came back");
            }

            if (ok)
                Debug.Print("every network card works");
            return ok ? 0 : 1;
        }

        // The driver's card, published after `after`; the name for a session, or null.
        private static string Find(DeviceManagerProxy network, string driver, ulong after, out ulong publication)
        {
            publication = after;
            while (network.NextPublished(publication, out var name, out publication, out _, out _) == Status.Ok)
            {
                if (name == driver + ".0")
                    return name;
            }

            return null;
        }

        private static bool Works(DeviceManagerProxy network, string driver, ulong after, out ulong publication, out string name)
        {
            string found = null;
            ulong number = 0;
            var endpoint = default(Endpoint);
            var isOpen = Program.Eventually(() => (found = Find(network, driver, after, out number)) != null && network.OpenSession(found, out endpoint) == Status.Ok);
            name = found;
            publication = number;
            if (!Program.Check(isOpen, "no card of " + driver + " was published"))
                return false;
            var ok = new Echo(new NetDeviceProxy(endpoint), name).Run();
            endpoint.Close();
            return ok;
        }

        /// <summary>Sends a frame of every length and looks at what comes back.</summary>
        private sealed class Echo
        {
            private readonly INetDevice _device;
            private readonly string _name;
            private readonly Notification _changed;
            private readonly byte[] _frame = new byte[4096];
            private int _least;
            private int _most;
            private ulong _address;
            private int _back;
            private bool _isWrong;

            public Echo(INetDevice device, string name)
            {
                _device = device;
                _name = name;
                _changed = Notification.Create(out _);
            }

            public bool Run()
            {
                var signal = _changed.ForSignalling(out var made);
                var status = made == Status.Ok ? _device.Open(signal, Bit, out _address, out var mtu, out var offloads) : made;
                if (!Program.Check(status == Status.Ok, _name + " could not be opened: " + (ulong)status))
                    return false;
                _device.Open(_changed.ForSignalling(out _), Bit, out _address, out mtu, out offloads);      // a second time ends the first
                _least = HeaderBytes;
                _most = (int)mtu + HeaderBytes;
                for (var i = 0; i < INetDevice.MaxBatches; i++)
                    Give(default);
                var isUp = false;
                Program.Check(Program.Eventually(() => _device.GetLink(out isUp, out _) != Status.Ok || isUp), _name + " has no link");
                var next = _least;
                while (isUp && _back < _most - _least + 1 && !_isWrong)
                {
                    while (next <= _most && next - _least - _back < Window)
                        next = Send(next);
                    if (!Take())
                        break;
                }

                var ok = Program.Check(isUp && !_isWrong && _back == _most - _least + 1, _name + ": " + _back + " frames came back");
                _changed.Close();
                return ok;
            }

            private void Give(MemoryObject used)
            {
                var batch = used;
                if (!batch.IsValid)
                {
                    var pages = PageBuffer.Allocate(BatchPages, out _);
                    batch = pages == null ? default : pages.Detach();
                }

                _device.Receive(batch);
            }

            // Up to eight at once.
            private int Send(int length)
            {
                var batch = NetBatch.Allocate(BatchPages, out _);
                if (batch == null)
                    return length;
                for (var i = 0; i < 8 && length <= _most; i++, length++)
                {
                    for (var at = 0; at < length; at++)
                        _frame[at] = Expected(length, at, isBack: false);
                    batch.TryAdd(_frame.AsSpan(0, length), new NetFrame(length));
                }

                _device.Send(batch.Detach(), (uint)batch.Count);
                return length;
            }

            // To the host's address, which is this card's with another first byte; what is behind the header depends on place and length.
            private byte Expected(int length, int at, bool isBack)
            {
                if (at < 12)
                {
                    var isHost = (at < 6) != isBack;
                    var part = at % 6;
                    var own = (byte)(_address >> (8 * part));
                    return isHost && part == 0 ? (byte)(own ^ 0x04) : own;
                }

                if (at < HeaderBytes)
                    return at == 12 ? (byte)0x88 : (byte)0xB5;
                var value = (byte)((at * 13) + (length * 7) + (at >> 8));
                return isBack ? (byte)~value : value;
            }

            private bool Take()
            {
                var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
                while (Clock.MonotonicNanoseconds < deadline)
                {
                    var status = _device.NextEnded(out var kind, out var frames, out var memory);
                    if (status == Status.WouldBlock)
                    {
                        _changed.Wait(WaitNanoseconds, out _);
                        continue;
                    }

                    if (status != Status.Ok)
                        return false;
                    if (kind == NetBatchKind.Sent)
                    {
                        memory.Close();
                        continue;
                    }

                    var batch = NetBatch.Open(memory, frames, out _);
                    for (var i = 0; batch != null && i < batch.Count; i++)
                        Check(batch, i);
                    Give(batch == null ? default : batch.Detach());
                    return true;
                }

                return false;
            }

            // They come in the order in which they were sent. A card may have filled a short one up to 60 bytes.
            private void Check(NetBatch batch, int index)
            {
                var isRead = batch.TryRead(index, _frame, out var frame);
                if (isRead && (_frame[12] != 0x88 || _frame[13] != 0xB5))
                    return;
                var length = _least + _back;
                var isRight = isRead && (frame.Length == length || (length < 60 && frame.Length == 60));
                for (var at = 0; isRight && at < length; at++)
                    isRight = _frame[at] == Expected(length, at, isBack: true);
                if (!isRight && !_isWrong)
                    Debug.Print(_name + ": the frame of " + length + " bytes came back wrong, with " + frame.Length);
                _isWrong |= !isRight;
                _back++;
            }
        }
    }
}
