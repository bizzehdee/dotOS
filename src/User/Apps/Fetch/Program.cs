#nullable enable
using System;
using System.Text;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Apps;
using DotOS.Interfaces;
using DotOS.Tls;

namespace DotOS.Fetch
{
    /// <summary>
    /// <c>fetch &lt;address&gt; [save [the most bytes]]</c> (#93): shows what is there as text, or with <c>save</c> puts it into <see cref="FileName"/> in its own directory, where the shell
    /// takes it from. What went wrong it writes to the console, and gives a status other than 0.
    /// </summary>
    internal static class Program
    {
        /// <summary>The shell knows it too.</summary>
        private const string FileName = "fetched";

        private const string Save = "save";
        private const int MaxMoves = 5;
        private const ulong MaxLimit = ulong.MaxValue / 100;
        private const int LineCharacters = 200;
        private const ulong Second = 1_000_000_000;
        private const ulong ConnectLimit = 30 * Second;
        private const ulong SilenceLimit = 60 * Second;

        private const string NotAllowed = "it may not use that part of the network; see app permissions fetch";

        private static ConsoleProxy? s_console;

        private static int Main(string[] args)
        {
            if (NativeApi.Console(out s_console) != Status.Ok)
                return 1;
            if (args.Length is 0 or > 3 || (args.Length >= 2 && args[1] != Save) || !TryReadLimit(args, out var most) || WebAddress.Read(args[0]) is not { } address)
                return Fail("that is no address; one is like https://example.org/file");
            IOutput? output = args.Length >= 2 ? FileOutput.Open(FileName, most) : new TextOutput();
            if (output == null)
                return Fail("there is no system disk to keep a file on");

            for (var moves = 0; ; moves++)
            {
                var reply = new HttpReply();
                // Only what this address needs, so that the owner is not asked about more (#223).
                var status = NativeApi.Network(HostReach.Of(address.Host), out var network);
                if (status != Status.Ok || network == null)
                    return Fail(status == Status.MissingRights ? NotAllowed : "there is no network");
                var problem = Get(network, address, reply, output);
                // A name can turn out to be of a machine nearby.
                if (problem == NotAllowed && (network.Reaches & AppAccess.Internet) != 0 && (network.Reaches & AppAccess.Local) == 0)
                {
                    network.Close();
                    if (NativeApi.Network(AppAccess.Local, out network) != Status.Ok || network == null)
                        return Fail(NotAllowed);
                    if ((network.Reaches & AppAccess.Local) != 0)
                        problem = Get(network, address, reply, output);
                }

                network.Close();
                if (problem.Length == 0 && reply.Code is 301 or 302 or 303 or 307 or 308)
                {
                    var next = address.Follow(reply.Location);
                    if (next == null || moves == MaxMoves)
                        return Fail(address.Host + " sends on to an address that is not followed");
                    address = next;
                    continue;
                }

                if (problem.Length == 0 && reply.Code != 200)
                    problem = address.Host + " answered with status " + reply.Code.ToString();
                if (problem.Length == 0 && !output.End())
                    problem = output.Problem;
                return problem.Length == 0 ? 0 : Fail(problem);
            }
        }

        // The reason why there is no whole answer, or nothing. Only what is in an answer with status 200 goes to the output.
        private static string Get(NetworkAccess network, WebAddress address, HttpReply reply, IOutput output)
        {
            IConnection connection;
            Status status;
            if (address.IsSecure)
            {
                status = network.ConnectSecurely(address.Host, address.Port, ConnectLimit, out var stream, out var failure, "http/1.1");
                if (status != Status.Ok || stream == null)
                    return failure.Problem != TlsProblem.None ? address.Host + " " + failure.Describe() : Describe(address, status);
                connection = new SecureConnection(stream);
            }
            else
            {
                status = network.Connect(address.Host, address.Port, ConnectLimit, out var socket);
                if (status != Status.Ok)
                    return Describe(address, status);
                connection = new PlainConnection(socket);
            }

            status = connection.Send(Ascii("GET " + address.Path + " HTTP/1.1\r\nHost: " + address.Authority + "\r\nUser-Agent: dotOS\r\nAccept: */*\r\nConnection: close\r\n\r\n"),
                SilenceLimit);
            var buffer = new byte[32 * 1024];
            var isTaken = true;
            HttpBodyTaker take = part => reply.Code != 200 || (isTaken = output.Write(part));
            while (status == Status.Ok)
            {
                status = connection.Receive(buffer, SilenceLimit, out var received);
                if (status != Status.Ok)
                    break;
                if (received == 0)
                {
                    reply.End();
                    break;
                }

                if (!reply.Add(buffer.AsSpan(0, received), take))
                    break;
            }

            connection.Close();
            return !isTaken ? output.Problem
                : reply.IsWhole ? string.Empty
                : reply.IsWrong ? address.Host + " gave an answer that is not HTTP, or not whole"
                : Describe(address, status);
        }

        private static string Describe(WebAddress address, Status status) => status switch
        {
            Status.NotFound => "there is no " + address.Host + ", or no way to it",
            Status.TimedOut => address.Host + " does not answer",
            Status.WouldBlock => "the network is not up, or has named no server for names",
            Status.PeerDied => address.Host + " did not take the connection, or broke it off",
            Status.MissingRights => NotAllowed,
            _ => address.Host + " cannot be reached: status " + ((ulong)status).ToString(),
        };

        // A third argument is the most bytes that it may be.
        private static bool TryReadLimit(string[] args, out ulong most)
        {
            most = ulong.MaxValue;
            if (args.Length < 3)
                return true;
            most = 0;
            foreach (var each in args[2].AsSpan())
            {
                if (each is < '0' or > '9' || most > MaxLimit)
                    return false;
                most = most * 10 + (ulong)(each - '0');
            }

            return args[2].Length != 0;
        }

        private static int Fail(string problem)
        {
            s_console?.Write("fetch: " + problem + "\n");
            return 1;
        }

        private static byte[] Ascii(string text)
        {
            var bytes = new byte[text.Length];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)text[i];
            return bytes;
        }

        private interface IConnection
        {
            Status Send(ReadOnlySpan<byte> data, ulong timeout);

            Status Receive(Span<byte> into, ulong timeout, out int received);

            void Close();
        }

        private sealed class PlainConnection : IConnection
        {
            private readonly TcpSocket _socket;

            public PlainConnection(TcpSocket socket) => _socket = socket;

            public Status Send(ReadOnlySpan<byte> data, ulong timeout) => _socket.Send(data, timeout, out _);

            public Status Receive(Span<byte> into, ulong timeout, out int received) => _socket.Receive(into, timeout, out received);

            public void Close() => _socket.Close();
        }

        private sealed class SecureConnection : IConnection
        {
            private readonly TlsStream _stream;

            public SecureConnection(TlsStream stream) => _stream = stream;

            public Status Send(ReadOnlySpan<byte> data, ulong timeout) => _stream.Send(data, timeout, out _);

            public Status Receive(Span<byte> into, ulong timeout, out int received) => _stream.Receive(into, timeout, out received);

            public void Close() => _stream.Close();
        }

        private interface IOutput
        {
            bool Write(ReadOnlySpan<byte> part);

            /// <summary>Why it did not take something.</summary>
            string Problem { get; }

            /// <summary>That was all; whether it is where it should be.</summary>
            bool End();
        }

        private sealed class FileOutput : IOutput
        {
            private readonly OpenedFile _file;

            private ulong _left;

            private FileOutput(OpenedFile file, ulong most)
            {
                _file = file;
                _left = most;
            }

            public string Problem { get; private set; } = "the disk did not take all of it";

            public static FileOutput? Open(string name, ulong most)
            {
                if (NativeApi.Data(out var directory) != Status.Ok)
                    return null;
                directory.Remove(name);             // what an earlier run left that did not get it all (#225)
                return directory.OpenFile(name, FileRights.Write, FileCreation.Always, out var file) == Status.Ok ? new FileOutput(file, most) : null;
            }

            public bool Write(ReadOnlySpan<byte> part)
            {
                if ((ulong)part.Length > _left)
                {
                    Problem = "it is longer than it should be";
                    return false;
                }

                _left -= (ulong)part.Length;
                return _file.Write(part) == Status.Ok;
            }

            public bool End()
            {
                var isThere = _file.Flush() == Status.Ok;
                _file.Close();
                return isThere;
            }
        }

        // Nothing in it may do anything to the terminal.
        private sealed class TextOutput : IOutput
        {
            private readonly StringBuilder _line = new StringBuilder();

            public string Problem => string.Empty;

            public bool Write(ReadOnlySpan<byte> part)
            {
                foreach (var each in part)
                {
                    if (each != '\n' && each != '\r')
                        _line.Append(each is (byte)'\t' or (>= (byte)' ' and <= (byte)'~') ? (char)each : '?');
                    if (each == '\n' || _line.Length == LineCharacters)
                        EndLine();
                }

                return true;
            }

            public bool End()
            {
                if (_line.Length != 0)
                    EndLine();
                return true;
            }

            private void EndLine()
            {
                s_console?.Write(_line.ToString() + "\n");
                _line.Clear();
            }
        }
    }
}
