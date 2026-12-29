using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.NetworkTests
{
    /// <summary>How fast data goes to a server in the test and comes from it (#88). The first byte says which; the server answers what it gets with one byte at the end.</summary>
    internal static class Speed
    {
        private const long Bytes = 32 * 1024 * 1024;
        private const int Rounds = 3;
        private const byte ToServer = 1;
        private const byte FromServer = 2;
        private const ulong WaitNanoseconds = 60_000_000_000;

        private static PageBuffer s_pages;

        /// <summary>Prints a line for each direction, with every round's KiB in a second.</summary>
        public static bool Measure(INetwork network, ulong host)
        {
            // The file says where on the host the server is. The card may still be without an address.
            var port = new byte[2];
            if (!Program.Check(Program.Eventually(() => Tftp.Fetch(network, 0, host, "port", port) == port.Length), "nobody says where the server is"))
                return false;
            var serverPort = (ushort)(port[0] | port[1] << 8);
            s_pages = PageBuffer.Allocate(ITcpSocket.MaxLongBytes / PageBuffer.PageBytes, out _);
            foreach (var way in new[] { ToServer, FromServer })
            {
                var line = way == ToServer ? "KiB/s sent:" : "KiB/s received:";
                for (var i = 0; i < Rounds; i++)
                {
                    var speed = Round(network, host, serverPort, way);
                    if (!Program.Check(speed != 0, "a measurement broke off"))
                        return false;
                    line += " " + speed;
                }

                Debug.Print(line);
            }

            return true;
        }

        private static ulong Round(INetwork network, ulong host, ushort port, byte way)
        {
            var changed = Notification.Create(out _);
            var signaller = changed.ForSignalling(out _);
            var isOpen = network.OpenTcp(0, host, port, signaller, out var endpoint) == Status.Ok;
            signaller.Close();
            var speed = 0UL;
            if (isOpen)
            {
                var socket = new TcpSocketProxy(endpoint);
                var began = Clock.MonotonicNanoseconds;
                if (Move(socket, changed, way))
                    speed = (ulong)Bytes * 1_000_000 / 1024 / ((Clock.MonotonicNanoseconds - began) / 1000);
                socket.Close();
                endpoint.Close();
            }

            changed.Close();
            return speed;
        }

        private static bool Move(ITcpSocket socket, Notification changed, byte way)
        {
            var first = new[] { way };
            Status status;
            while ((status = socket.Send(first, out _)) == Status.WouldBlock)
                changed.Wait(WaitNanoseconds, out _);
            for (long left = way == ToServer ? Bytes : 0; left > 0 && status == Status.Ok;)
            {
                status = socket.SendLong((uint)Math.Min(left, (long)s_pages.Length), s_pages.Detach(), out var buffer, out var taken);
                s_pages = PageBuffer.Open(buffer, out _);
                left -= taken;
                if (status == Status.WouldBlock)
                    status = changed.Wait(WaitNanoseconds, out _);
            }

            if (status == Status.Ok)
                status = socket.Finish();
            for (long received = 0; status == Status.Ok;)
            {
                status = socket.ReceiveLong(s_pages.Detach(), out var buffer, out var length);
                s_pages = PageBuffer.Open(buffer, out _);
                received += length;
                if (status == Status.Ok && length == 0)
                    return received == (way == ToServer ? 1 : Bytes);
                if (status == Status.WouldBlock)
                    status = changed.Wait(WaitNanoseconds, out _);
            }

            return false;
        }
    }
}
