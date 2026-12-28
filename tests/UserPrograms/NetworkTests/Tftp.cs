using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Tests.NetworkTests
{
    /// <summary>Fetches a file from the server that is part of QEMU's networks (RFC 1350): many messages of UDP both ways.</summary>
    internal static class Tftp
    {
        private const ushort ServerPort = 69;
        private const int BlockBytes = 512;
        private const int HeaderBytes = 4;
        private const int MostTries = 10;
        private const ulong WaitNanoseconds = 1_000_000_000;

        /// <summary>The file's length, or -1. Its byte at <c>i</c> has to be what <see cref="Expected"/> says.</summary>
        public static int Fetch(INetwork network, ulong high, ulong low, string name)
        {
            var arrived = Notification.Create(out _);
            var signaller = arrived.ForSignalling(out _);
            var opened = network.OpenUdp(0, 0, 0, signaller, out var endpoint, out _);
            signaller.Close();
            if (opened != Status.Ok)
                return -1;
            var socket = new UdpSocketProxy(endpoint);
            var length = Fetch(socket, arrived, high, low, Request(name));
            socket.Close();
            endpoint.Close();
            arrived.Close();
            return length;
        }

        public static byte Expected(int at) => (byte)((at * 7) + (at >> 8));

        private static int Fetch(IUdpSocket socket, Notification arrived, ulong high, ulong low, byte[] request)
        {
            var next = request;
            var port = ServerPort;
            var length = 0;
            var block = 1;
            for (var tries = 0; tries < MostTries; tries++)
            {
                if (socket.Send(high, low, port, next) != Status.Ok)
                    return -1;
                while (arrived.Wait(WaitNanoseconds, out _) == Status.Ok)
                {
                    while (socket.Receive(out var fromHigh, out var from, out var fromPort, out var data) == Status.Ok)
                    {
                        if (fromHigh != high || from != low || data.Length < HeaderBytes || data[1] != 3 || ((data[2] << 8) | data[3]) != block)
                            continue;
                        for (var i = HeaderBytes; i < data.Length; i++)
                        {
                            if (data[i] != Expected(length++))
                                return -1;
                        }

                        port = fromPort;
                        next = new byte[] { 0, 4, data[2], data[3] };
                        socket.Send(high, low, port, next);
                        if (data.Length < HeaderBytes + BlockBytes)
                            return length;
                        block++;
                        tries = 0;
                    }
                }
            }

            return -1;
        }

        private static byte[] Request(string name)
        {
            const string Mode = "octet";
            var request = new byte[2 + name.Length + 1 + Mode.Length + 1];
            request[1] = 1;
            for (var i = 0; i < name.Length; i++)
                request[2 + i] = (byte)name[i];
            for (var i = 0; i < Mode.Length; i++)
                request[3 + name.Length + i] = (byte)Mode[i];
            return request;
        }
    }
}
