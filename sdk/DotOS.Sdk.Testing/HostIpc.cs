using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;

namespace DotOS.Ipc
{
    /// <summary>
    /// What a generated dispatcher implements (#46), as in the runtime. On the host a dispatcher is served in-process by
    /// <see cref="DotOS.Sdk.Testing.HostIpc"/>.
    /// </summary>
    public interface IIpcDispatcher
    {
        ushort Protocol { get; }

        Status Dispatch(ushort method, ref IpcReader request, ref IpcWriter reply);
    }

    /// <summary>
    /// Generated proxies' one call, on the host (#47): the request goes straight to the dispatcher served on the endpoint,
    /// laid out and checked exactly as between processes, so a test exercises the same encoding. A stopped or unknown
    /// endpoint gives <see cref="Status.PeerDied"/>, as a dead server would.
    /// </summary>
    public static class IpcClient
    {
        public static Status Call(Endpoint endpoint, ulong label, ref IpcWriter request, out IpcReader reply)
        {
            reply = default;
            if (request.Overflowed)
                return Status.InvalidArgument;
            if (!DotOS.Sdk.Testing.HostIpc.TryFind(endpoint, out var dispatcher, out var badge))
                return Status.PeerDied;

            var incoming = default(IpcReader);
            incoming.From(ref request, label);
            var outgoing = new IpcWriter();
            Status status;
            var previous = IpcServer.CallerBadge;
            IpcServer.SetCallerBadge(badge);
            try
            {
                status = IpcWire.Protocol(label) != dispatcher.Protocol
                    ? Status.NotImplemented
                    : dispatcher.Dispatch(IpcWire.Method(label), ref incoming, ref outgoing);
            }
            finally
            {
                IpcServer.SetCallerBadge(previous);
            }

            if (incoming.Failed || outgoing.Overflowed)
            {
                status = Status.InvalidArgument;
                outgoing.Clear();
            }

            reply.From(ref outgoing, (ulong)status);
            return Status.Ok;
        }
    }

    /// <summary>The server side on the host (#47): the calling capability's badge, as the dispatcher sees it during a call.</summary>
    public static class IpcServer
    {
        private static readonly AsyncLocal<ulong> s_callerBadge = new();

        public static ulong CallerBadge => s_callerBadge.Value;

        /// <summary>As in the runtime, for a server's code; on the host nothing is left to close, since a reply's handles are the caller's.</summary>
        public static bool ReleaseAfterReply(ulong handle) => true;

        internal static void SetCallerBadge(ulong badge) => s_callerBadge.Value = badge;
    }
}

namespace DotOS.Ipc
{
    public readonly partial struct Endpoint
    {
        /// <summary>On the host a capability carries no rights (#213).</summary>
        public Status GetRights(out DotOS.Abi.Rights rights)
        {
            rights = DotOS.Abi.Rights.None;
            return IsValid ? Status.Ok : Status.InvalidHandle;
        }

        /// <summary>Gives up this capability, on the host (#75): calls through it give PeerDied, those through others go on.</summary>
        public Status Close()
        {
            DotOS.Sdk.Testing.HostIpc.Stop(this);
            return Status.Ok;
        }
    }
}

namespace DotOS.Sdk.Testing
{
    using DotOS.Ipc;

    /// <summary>
    /// Serves dispatchers in-process for host tests (#47): <see cref="Serve"/> gives an endpoint whose calls reach the
    /// dispatcher with a badge, as a badged capability would; <see cref="Stop"/> ends it, so later calls give PeerDied.
    /// </summary>
    public static class HostIpc
    {
        private static readonly object s_lock = new();
        private static readonly Dictionary<ulong, (IIpcDispatcher Dispatcher, ulong Badge)> s_served = new();
        private static ulong s_next = 0x1000;

        public static Endpoint Serve(IIpcDispatcher dispatcher, ulong badge = 0)
        {
            lock (s_lock)
            {
                var handle = ++s_next;
                s_served[handle] = (dispatcher, badge);
                return new Endpoint(handle);
            }
        }

        /// <summary>Another capability to the same server, with its own badge: how a server tells two clients apart.</summary>
        public static Endpoint WithBadge(Endpoint endpoint, ulong badge)
        {
            lock (s_lock)
            {
                if (!s_served.TryGetValue(endpoint.Handle, out var served))
                    return default;
                var handle = ++s_next;
                s_served[handle] = (served.Dispatcher, badge);
                return new Endpoint(handle);
            }
        }

        public static void Stop(Endpoint endpoint)
        {
            lock (s_lock)
                s_served.Remove(endpoint.Handle);
        }

        internal static bool TryFind(Endpoint endpoint, out IIpcDispatcher dispatcher, out ulong badge)
        {
            lock (s_lock)
            {
                var found = s_served.TryGetValue(endpoint.Handle, out var served);
                dispatcher = served.Dispatcher;
                badge = served.Badge;
                return found;
            }
        }
    }
}

namespace DotOS.User.Runtime
{
    using System.Collections.Generic;

    /// <summary>The runtime's debug log, on the host (#47): written to the console and kept, so a test can check it.</summary>
    public static class Debug
    {
        private static readonly object s_lock = new();
        private static readonly List<string> s_lines = new();

        public static void Print(string text)
        {
            lock (s_lock)
                s_lines.Add(text);
            System.Console.WriteLine(text);
        }

        /// <summary>Every line printed so far.</summary>
        public static IReadOnlyList<string> Lines
        {
            get
            {
                lock (s_lock)
                    return s_lines.ToArray();
            }
        }

        public static void Clear()
        {
            lock (s_lock)
                s_lines.Clear();
        }
    }
}
