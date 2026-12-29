using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.NetworkTests
{
    /// <summary>
    /// The Network subsystem in the guest (#88). Initial handles: 3 Network as a program that may reach the network, 4 without a role, 5 Device as
    /// an admin. Each of three cards has a network of QEMU's: 10.0.11.0/24 with fd00:11::/64, and the next two, where the host is 2 and gives the
    /// guest 15. "stack" ends with Init killing Network; "stack-again" finds everything working again. "speed" measures instead, on the first card alone.
    /// </summary>
    internal static class Program
    {
        private const ulong V4 = 0xFFFF_0000_0000;
        private const ulong Loopback = V4 | 0x7F000001;
        private const uint FirstNetwork = 0x0A000B00;       // 10.0.11.0
        private const ulong FirstNetwork6 = 0xFD00_0011_0000_0000;      // fd00:11::/64
        private const uint Host = 2;
        private const uint Own = 15;
        private const ushort ServedPort = 7000;
        private const int FileBytes = 100_000;
        private const uint PingMilliseconds = 5000;
        private const ulong WaitNanoseconds = 60_000_000_000;

        private static readonly string[] s_drivers = { "virtio-net", "e1000e", "usb-net" };

        private static NetworkProxy s_network;

        private static int Main(string[] args)
        {
            s_network = new NetworkProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)));
            if (args.Length == 1 && args[0] == "speed")
                return Speed.Measure(s_network, V4 | FirstNetwork | Host) ? 0 : 1;
            var plain = new NetworkProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var devices = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            if (!Check(IsRefused(plain), "a caller without a role reaches the network") || !Check(ReachesItself(), "the machine does not reach itself"))
                return 1;
            var numbers = new ulong[s_drivers.Length];
            for (var i = 0; i < s_drivers.Length; i++)
            {
                if (!Works(i, 0, out numbers[i]))
                    return 1;
            }

            if (args.Length == 1 && args[0] == "stack-again")
            {
                Debug.Print("a restarted Network has its addresses again");
                return 0;
            }

            for (var i = 0; i < s_drivers.Length; i++)
            {
                if (!Check(devices.Kill(s_drivers[i]) == Status.Ok, s_drivers[i] + " could not be killed") || !Works(i, numbers[i], out numbers[i]))
                    return 1;
            }

            // The host reads this line, and connects.
            var failure = Connections.Serve(s_network, ServedPort, () => Debug.Print("waits for a connection"));
            if (!Check(failure == null, "from the host: " + failure))
                return 1;

            // The host reads these lines, and pulls the adapter out and puts it back.
            var last = s_drivers.Length - 1;
            Debug.Print("every card has its address and reaches the host, also with a new driver");
            if (!Check(Eventually(() => Find(s_drivers[last], 0) == 0), "the adapter's interface did not go"))
                return 1;
            Debug.Print("the adapter's interface is gone");
            if (!Works(last, numbers[last], out _))
                return 1;
            Debug.Print("the adapter's interface came back");
            return 0;
        }

        private static bool IsRefused(INetwork plain)
        {
            var signal = Notification.Create(out _);
            return plain.NextInterface(0, out _, out _, out _, out _, out _) == Status.MissingRights
                && plain.Watch(signal.ForSignalling(out _)) == Status.MissingRights
                && plain.BeginPing(0, Loopback, PingMilliseconds, signal.ForSignalling(out _), out _) == Status.MissingRights
                && plain.OpenUdp(0, 0, 0, signal.ForSignalling(out _), out _, out _) == Status.MissingRights
                && plain.OpenTcp(0, Loopback, 80, signal.ForSignalling(out _), out _) == Status.MissingRights
                && plain.ListenTcp(0, 0, 0, signal.ForSignalling(out _), out _, out _) == Status.MissingRights;
        }

        // A ping, and the longest message there is, which goes in fragments.
        private static bool ReachesItself()
        {
            if (!Ping(0, Loopback))
                return false;
            var arrived = Notification.Create(out _);
            if (s_network.OpenUdp(0, Loopback, 0, arrived.ForSignalling(out _), out var endpoint, out var port) != Status.Ok
                || s_network.OpenUdp(0, 0, port, arrived.ForSignalling(out _), out _, out _) != Status.AlreadyExists)
                return false;
            var socket = new UdpSocketProxy(endpoint);
            var pages = PageBuffer.Allocate(IUdpSocket.MaxBytes / PageBuffer.PageBytes + 1, out _);
            var data = new byte[IUdpSocket.MaxBytes];
            for (var i = 0; i < data.Length; i++)
                data[i] = Expected(i);
            pages.Write(0, data);
            if (socket.SendLong(0, Loopback, port, IUdpSocket.MaxBytes, pages.Detach(), out var buffer) != Status.Ok || arrived.Wait(WaitNanoseconds, out _) != Status.Ok
                || socket.Receive(out _, out _, out _, out _) != Status.NoSpace
                || socket.ReceiveLong(buffer, out buffer, out _, out var from, out var fromPort, out var length) != Status.Ok)
                return false;
            pages = PageBuffer.Open(buffer, out _);
            pages.Read(0, data);
            pages.Close();
            var isRight = from == Loopback && fromPort == port && length == IUdpSocket.MaxBytes;
            for (var i = 0; i < data.Length; i++)
                isRight &= data[i] == Expected(i);
            isRight &= socket.Close() == Status.Ok && socket.Close() == Status.PeerDied;
            endpoint.Close();
            return isRight;
        }

        // The card's interface, another than `before`, gets its address, and the host answers through it.
        private static bool Works(int card, ulong before, out ulong number)
        {
            var name = s_drivers[card];
            var network = V4 | (FirstNetwork + ((ulong)card << 8));
            ulong found = 0;
            var hasAddress = Eventually(() => (found = Find(name, before)) != 0 && HasAddress(found, network | Own));
            number = found;
            if (!Check(hasAddress, name + " got no address") || !Check(Ping(0, network | Host), name + ": the host does not answer a ping"))
                return false;
            return Transfers(name, 0, network | Host, 0) && Works6(name, found, FirstNetwork6 + ((ulong)card << 32), card == 0 && before == 0);
        }

        // The same in the network that its router told of, where the interface gave itself two addresses.
        private static bool Works6(string name, ulong number, ulong network, bool tells)
        {
            if (!Check(Eventually(() => AddressesIn(number, network, tells: false) == 2), name + " has no two addresses of IPv6")
                || !Check(Ping(network, Host), name + ": the host does not answer a ping over IPv6"))
                return false;
            if (tells)
                AddressesIn(number, network, tells: true);
            return Transfers(name + " over IPv6", network, Host, 2);
        }

        // A file by UDP, and a connection to the server whose port is at a place in the file "ports".
        private static bool Transfers(string name, ulong high, ulong low, int place)
        {
            var file = new byte[FileBytes];
            var length = Tftp.Fetch(s_network, high, low, "file", file);
            var isRight = length == FileBytes;
            for (var i = 0; i < length; i++)
                isRight &= file[i] == Expected(i);
            if (!Check(isRight, name + ": the file did not come: " + length))
                return false;
            var ports = new byte[4];
            if (!Check(Tftp.Fetch(s_network, high, low, "ports", ports) == ports.Length, name + ": no ports"))
                return false;
            var failure = Connections.Echo(s_network, high, low, (ushort)(ports[place] | ports[place + 1] << 8));
            return Check(failure == null, name + ": " + failure);
        }

        private static byte Expected(int at) => (byte)((at * 7) + (at >> 8));

        private static int AddressesIn(ulong number, ulong network, bool tells)
        {
            var count = 0;
            for (uint i = 0; s_network.AddressAt(number, i, out var high, out var low, out _) == Status.Ok; i++)
            {
                if (high != network)
                    continue;
                count++;
                if (tells)
                    Debug.Print("virtio-net has " + low.ToString("x"));
            }

            return count;
        }

        private static bool HasAddress(ulong number, ulong address)
        {
            for (uint i = 0; s_network.AddressAt(number, i, out var high, out var low, out var prefix) == Status.Ok; i++)
            {
                if (high == 0 && low == address)
                    return prefix == 24;
            }

            return false;
        }

        private static ulong Find(string driver, ulong before)
        {
            ulong number = 0;
            while (s_network.NextInterface(number, out number, out var name, out _, out _, out _) == Status.Ok)
            {
                if (name == driver + ".0" && number != before)
                    return number;
            }

            return 0;
        }

        private static bool Ping(ulong high, ulong low)
        {
            var done = Notification.Create(out _);
            var signaller = done.ForSignalling(out _);
            var status = s_network.BeginPing(high, low, PingMilliseconds, signaller, out var ping);
            signaller.Close();
            var isAnswered = status == Status.Ok && done.Wait(WaitNanoseconds, out _) == Status.Ok && s_network.EndPing(ping, out var result, out var nanoseconds) == Status.Ok
                && result == PingResult.Answered && nanoseconds != 0;
            done.Close();
            return isAnswered;
        }

        internal static bool Eventually(Func<bool> condition)
        {
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                if (condition())
                    return true;
                Thread.Sleep(20);
            }

            return false;
        }

        internal static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print(failure);
            return condition;
        }
    }
}
