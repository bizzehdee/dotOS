using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.NetworkApp
{
    /// <summary>
    /// The network from inside an app (#90): UDP, connections one by one and several with one signal, names, limits, a port of its own (#91), and what happens when the Network
    /// subsystem is killed, which Init does once the name <see cref="Ready"/> is there. The host is 10.0.11.2; the port of its echo server is in
    /// the file "ports", which QEMU serves. Exits 0 when all of that works.
    /// </summary>
    public static class Program
    {
        private const string Host = "10.0.11.2";
        private const string Ready = "test.network-app-ready";
        private const string Again = "test.network-app-again";
        private const ushort OwnPort = 7000;
        private const ulong Second = 1_000_000_000;
        private const ulong Patience = 60 * Second;
        private const int Together = 4;
        private const int EachBytes = 200_000;

        // One for all: each large array takes capabilities until it is collected.
        private static readonly byte[] s_piece = new byte[ITcpSocket.MaxLongBytes];

        public static int Main()
        {
            if (!Check(InitialHandles.Describe() == "endpoint(send) endpoint(send) - -", "holds " + InitialHandles.Describe())
                || !Check(NativeApi.Network(out var network) == Status.Ok, "has no network"))
                return 1;
            // As an app does that crashes: what it has open is for the system to close (#184).
            if (Arguments.Are("leave"))
                return Check(network.ListenTcp(OwnPort, out _) == Status.Ok, "may not listen") ? 0 : 1;
            NetworkAddress.TryParse(Host, out var host);
            if (!Check(FetchPort(network, host, out var port), "got no port by UDP")
                || !Check(EchoesOne(network, port), "lost something on one connection")
                || !Check(EchoesBothWays(network, port), "lost something with a thread for each way")
                || !Check(EchoesTogether(network, host, port), "lost something on several connections")
                || !Check(KnowsNames(network), "does not find names")
                || !Check(HasLimits(network, host, port), "has other limits")
                || !Check(StaysInside(network), "reaches the internet, or another port")
                || !Check(LetsOneIn(network), "was not reached from outside"))
                return 1;
            Debug.Print("reached the network");
            if (!Check(SurvivesNetwork(network, port), "did not get over the end of Network"))
                return 1;
            Debug.Print("reached the network again after it was restarted");
            if (!Check(IsBlocked(), "kept the network after it was blocked"))
                return 1;
            Debug.Print("lost the network when it was blocked");
            return 0;
        }

        // The file has the port in its first two bytes, the lower first (RFC 1350: one block is enough).
        private static bool FetchPort(NetworkAccess network, NetworkAddress host, out ushort port)
        {
            port = 0;
            if (network.OpenUdp(out var socket) != Status.Ok)
                return false;
            var request = new byte[] { 0, 1, (byte)'p', (byte)'o', (byte)'r', (byte)'t', (byte)'s', 0, (byte)'o', (byte)'c', (byte)'t', (byte)'e', (byte)'t', 0 };
            var answer = new byte[600];
            var isThere = false;
            // Without an address yet there is no way there.
            for (var until = Clock.MonotonicNanoseconds + Patience; !isThere && Clock.MonotonicNanoseconds < until;)
            {
                if (socket.Send(host, 69, request) == Status.Ok && socket.Receive(answer, Second, out var length, out var from, out _) == Status.Ok)
                    isThere = length >= 6 && answer[1] == 3 && from.Equals(host);
                else
                    Thread.Sleep(100);
            }

            port = (ushort)(answer[4] | answer[5] << 8);
            socket.Close();
            return isThere;
        }

        // With the calls that wait: small pieces, then large ones.
        private static bool EchoesOne(NetworkAccess network, ushort port)
        {
            if (network.Connect(Host, port, Patience, out var socket) != Status.Ok)
                return false;
            var isRight = socket.KeepAlive() == Status.Ok && socket.KeepAlive(5) == Status.InvalidArgument && socket.SetPrompt(true) == Status.Ok
                && socket.GetPeer(out var peer, out var peerPort) == Status.Ok && peer.ToString() == Host && peerPort == port
                && socket.Receive(s_piece, Second / 10, out _) == Status.TimedOut;
            foreach (var length in new[] { 1, 10, 1000, 1001, s_piece.Length })
            {
                Fill(s_piece, 0, length, length);
                isRight = isRight && socket.Send(s_piece.AsSpan(0, length), Patience, out var sent) == Status.Ok && sent == length;
                s_piece.AsSpan(0, length).Clear();
                // In pieces of another size than it was sent in.
                for (var at = 0; isRight && at < length;)
                {
                    isRight = socket.Receive(s_piece.AsSpan(at, Math.Min(length - at, length > 1001 ? length : 7)), Patience, out var received) == Status.Ok && received > 0;
                    at += received;
                }

                isRight = isRight && IsFilled(s_piece, 0, length, length);
            }

            isRight = isRight && socket.Finish() == Status.Ok && socket.Receive(s_piece, Patience, out var last) == Status.Ok && last == 0;
            socket.Close();
            return isRight && socket.TryReceive(s_piece, out _) != Status.Ok;
        }

        // One thread sends and another receives, and both have to wait for room or for more again and again (#252).
        private static bool EchoesBothWays(NetworkAccess network, ushort port)
        {
            if (network.Connect(Host, port, Patience, out var socket) != Status.Ok)
                return false;
            var hasSent = false;
            var data = new byte[2 * EachBytes];
            Fill(data, 0, data.Length, 3);
            var sender = Thread.Start(() => hasSent = socket.Send(data, Patience, out var sent) == Status.Ok && sent == data.Length && socket.Finish() == Status.Ok);
            var isRight = sender != null;
            var received = 0;
            var length = 1;
            while (isRight && length != 0)
            {
                isRight = socket.Receive(s_piece, Patience, out length) == Status.Ok && IsFilled(s_piece, received, length, 3);
                received += length;
            }

            sender?.Join();
            socket.Close();
            return isRight && hasSent && received == data.Length;
        }

        // One thread and one signal for all.
        private static bool EchoesTogether(NetworkAccess network, NetworkAddress host, ushort port)
        {
            if (SocketSignal.Create(out var signal) != Status.Ok)
                return false;
            var sockets = new TcpSocket[Together];
            var sent = new int[Together];
            var received = new int[Together];
            for (var i = 0; i < Together; i++)
            {
                if (network.BeginConnect(host, port, signal, out sockets[i]) != Status.Ok)
                    return false;
            }

            var done = 0;
            while (done < Together)
            {
                var isMoving = false;
                for (var i = 0; i < Together; i++)
                {
                    if (sockets[i] == null)
                        continue;
                    if (sockets[i].GetState(out var state) != Status.Ok)
                        return false;
                    if (state == TcpState.Opening)
                        continue;
                    if (sent[i] < EachBytes)
                    {
                        var length = Math.Min(EachBytes - sent[i], 30_000);
                        Fill(s_piece, sent[i], length, i);
                        var status = sockets[i].TrySend(s_piece.AsSpan(0, length), out var part);
                        if (status != Status.Ok && status != Status.WouldBlock)
                            return false;
                        sent[i] += part;
                        isMoving |= part != 0;
                        if (sent[i] == EachBytes && sockets[i].Finish() != Status.Ok)
                            return false;
                    }

                    var came = sockets[i].TryReceive(s_piece, out var count);
                    if (came == Status.WouldBlock)
                        continue;
                    if (came != Status.Ok || !IsFilled(s_piece, received[i], count, i))
                        return false;
                    isMoving = true;
                    received[i] += count;
                    if (count != 0)
                        continue;
                    if (received[i] != EachBytes)
                        return false;
                    sockets[i].Close();
                    sockets[i] = null;
                    done++;
                }

                if (!isMoving && done < Together && signal.Wait(Patience) != Status.Ok)
                    return false;
            }

            signal.Close();
            return true;
        }

        private static bool KnowsNames(NetworkAccess network) =>
            network.Find("localhost", Patience, out var own) == Status.Ok && own.Length == 2 && own[0].ToString() == "::1" && own[1].ToString() == "127.0.0.1"
            && network.Find("example.com", Patience, out _) == Status.MissingRights          // that needs the internet
            && network.Connect("localhost", 1, Patience, out _) == Status.PeerDied;                 // nobody listens there

        // 16 connections and 8 sockets of UDP, and again as many once they are closed.
        private static bool HasLimits(NetworkAccess network, NetworkAddress host, ushort port)
        {
            if (SocketSignal.Create(out var signal) != Status.Ok)
                return false;
            var isRight = true;
            for (var round = 0; round < 2; round++)
            {
                var connections = new TcpSocket[16];
                for (var i = 0; i < connections.Length; i++)
                    isRight &= network.BeginConnect(host, port, signal, out connections[i]) == Status.Ok;
                isRight &= network.BeginConnect(host, port, signal, out _) == Status.QuotaExceeded;
                var sockets = new UdpSocket[8];
                for (var i = 0; i < sockets.Length; i++)
                    isRight &= network.OpenUdp(signal, out sockets[i]) == Status.Ok;
                isRight &= network.OpenUdp(signal, out _) == Status.QuotaExceeded;
                foreach (var each in connections)
                    each?.Close();
                foreach (var each in sockets)
                    each?.Close();
            }

            signal.Close();
            return isRight;
        }

        // Its manifest names neither.
        private static bool StaysInside(NetworkAccess network) =>
            network.Connect("192.0.2.1", 80, Patience, out _) == Status.MissingRights && network.ListenTcp(OwnPort + 1, out _) == Status.MissingRights
            && network.ListenUdp(OwnPort, out _) == Status.MissingRights;

        // The test on the host connects once it sees the line, and wants back what it sends.
        private static bool LetsOneIn(NetworkAccess network)
        {
            if (network.ListenTcp(OwnPort, out var server) != Status.Ok)
                return false;
            Debug.Print("waits for a connection");
            var status = server.Accept(Patience, out var socket);
            while (status == Status.Ok)
            {
                status = socket.Receive(s_piece, Patience, out var length);
                if (status == Status.Ok && length == 0)
                    break;
                if (status == Status.Ok)
                    status = socket.Send(s_piece.AsSpan(0, length), Patience, out _);
            }

            if (status == Status.Ok)
                status = socket.Finish();
            socket?.Close();
            server.Close();
            return status == Status.Ok;
        }

        private static bool Tell(string name)
        {
            var service = Endpoint.Create(out var made);
            return made == Status.Ok && Names.Register(name, service.ForSending(0, out _)) == Status.Ok;
        }

        private static bool IsBlocked()
        {
            if (NativeApi.Network(out var network) != Status.Ok || network.ListenTcp(OwnPort, out var server) != Status.Ok || !Tell(Again))
                return false;
            return server.Accept(Patience, out _) == Status.PeerDied && NativeApi.Network(out _) == Status.MissingRights && NativeApi.AllowListening() == Status.MissingRights;
        }

        private static bool SurvivesNetwork(NetworkAccess network, ushort port)
        {
            if (network.Connect(Host, port, Patience, out var socket) != Status.Ok)
                return false;
            if (!Tell(Ready))
                return false;
            Status status;
            for (var tries = 0; (status = socket.TryReceive(s_piece, out _)) == Status.WouldBlock && tries < 3000; tries++)
                Thread.Sleep(20);
            socket.Close();
            if (status != Status.PeerDied)
                return false;
            network.Close();
            // The new one has no address at first.
            for (var tries = 0; tries < 600; tries++)
            {
                if (NativeApi.Network(out network) == Status.Ok && network.Connect(Host, port, 10 * Second, out socket) == Status.Ok)
                {
                    socket.Close();
                    return EchoesOne(network, port) && LetsOneIn(network);
                }

                Thread.Sleep(100);
            }

            return false;
        }

        private static void Fill(byte[] into, int from, int length, int seed)
        {
            for (var i = 0; i < length; i++)
                into[i] = Expected(from + i, seed);
        }

        private static bool IsFilled(byte[] bytes, int from, int length, int seed)
        {
            for (var i = 0; i < length; i++)
            {
                if (bytes[i] != Expected(from + i, seed))
                    return false;
            }

            return true;
        }

        private static byte Expected(int at, int seed) => (byte)((at * 7) + (at >> 8) + seed);

        private static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print(failure);
            return condition;
        }
    }
}
