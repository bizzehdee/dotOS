using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Tests.NetworkTests
{
    /// <summary>Connections of TCP to a server that sends everything back, and from a client that wants it back (#88).</summary>
    internal static class Connections
    {
        private const int Bytes = 1024 * 1024;
        private const int BufferPages = 16;
        private const ulong WaitNanoseconds = 60_000_000_000;

        // One for all: each large array takes capabilities until it is collected.
        private static readonly byte[] s_piece = new byte[ITcpSocket.MaxLongBytes];

        /// <summary>Sends a mebibyte there and back; what went wrong, or null.</summary>
        public static string Echo(INetwork network, ulong high, ulong low, ushort port)
        {
            var changed = Notification.Create(out _);
            var signaller = changed.ForSignalling(out _);
            var status = network.OpenTcp(high, low, port, signaller, out var endpoint);
            signaller.Close();
            if (status != Status.Ok)
            {
                changed.Close();
                return "not opened: " + (int)status;
            }

            var socket = new TcpSocketProxy(endpoint);
            var failure = Echo(socket, changed);
            socket.Close();
            endpoint.Close();
            changed.Close();
            return failure;
        }

        /// <summary>Lets a client in and sends back what it sends, until it has finished; what went wrong, or null.</summary>
        public static string Serve(INetwork network, ushort port, Action listens)
        {
            var arrived = Notification.Create(out _);
            var signaller = arrived.ForSignalling(out _);
            var status = network.ListenTcp(0, 0, port, signaller, out var endpoint, out _);
            signaller.Close();
            if (status != Status.Ok)
                return "does not listen: " + (int)status;
            listens();
            var listener = new TcpListenerProxy(endpoint);
            var changed = Notification.Create(out _);
            signaller = changed.ForSignalling(out _);
            if (arrived.Wait(WaitNanoseconds, out _) != Status.Ok || listener.Accept(signaller, out var accepted) != Status.Ok)
                return "nobody came";
            signaller.Close();
            var socket = new TcpSocketProxy(accepted);
            var pages = PageBuffer.Allocate(BufferPages, out _);
            var failure = SendBack(socket, changed, ref pages);
            pages.Close();
            socket.Close();
            accepted.Close();
            changed.Close();
            listener.Close();
            endpoint.Close();
            arrived.Close();
            return failure;
        }

        private static string Echo(ITcpSocket socket, Notification changed)
        {
            var sent = 0;
            var received = 0;
            var piece = s_piece;
            var pages = PageBuffer.Allocate(BufferPages, out _);
            string failure = null;
            var isDone = false;
            while (failure == null && !isDone)
            {
                var isIdle = true;
                if (sent < Bytes)
                {
                    var length = Math.Min(Bytes - sent, piece.Length);
                    for (var i = 0; i < length; i++)
                        piece[i] = At(sent + i);
                    pages.Write(0, piece.AsSpan(0, length));
                    var status = socket.SendLong((uint)length, pages.Detach(), out var buffer, out var taken);
                    pages = PageBuffer.Open(buffer, out _);
                    if (status != Status.Ok && status != Status.WouldBlock)
                        failure = "not sent after " + sent + ": " + (int)status;
                    isIdle = taken == 0;
                    sent += (int)taken;
                    if (sent == Bytes)
                        socket.Finish();
                }

                var got = socket.ReceiveLong(pages.Detach(), out var filled, out var count);
                pages = PageBuffer.Open(filled, out _);
                if (got == Status.Ok && count == 0)
                    isDone = true;
                else if (got != Status.Ok && got != Status.WouldBlock)
                    failure = "not received after " + received + ": " + (int)got;
                pages.Read(0, piece.AsSpan(0, (int)count));
                for (var i = 0; i < (int)count && failure == null; i++)
                {
                    if (piece[i] != At(received++))
                        failure = "another byte at " + (received - 1);
                }

                if (isIdle && count == 0 && !isDone && failure == null && changed.Wait(WaitNanoseconds, out _) != Status.Ok)
                    failure = "nothing more after " + sent + " and " + received;
            }

            pages.Close();
            return failure ?? (received == Bytes ? null : "finished after " + received);
        }

        private static string SendBack(ITcpSocket socket, Notification changed, ref PageBuffer pages)
        {
            while (true)
            {
                var status = socket.ReceiveLong(pages.Detach(), out var buffer, out var length);
                if (status == Status.Ok && length == 0)
                {
                    pages = PageBuffer.Open(buffer, out _);
                    return socket.Finish() == Status.Ok ? null : "not finished";
                }

                pages = PageBuffer.Open(buffer, out _);
                pages.Read(0, s_piece.AsSpan(0, (int)length));
                for (var at = 0; at < (int)length;)
                {
                    var sent = socket.Send(s_piece.AsSpan(at, Math.Min((int)length - at, ITcpSocket.MaxShortBytes)), out var taken);
                    at += (int)taken;
                    if (sent == Status.WouldBlock)
                        sent = changed.Wait(WaitNanoseconds, out _);
                    if (sent != Status.Ok)
                        return "not sent back: " + (int)sent;
                }

                if (status == Status.WouldBlock)
                    status = changed.Wait(WaitNanoseconds, out _);
                if (status != Status.Ok)
                    return "not received: " + (int)status;
            }
        }

        private static byte At(int place) => (byte)((place * 11) + (place >> 9));
    }
}
