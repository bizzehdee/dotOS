using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>What came of <see cref="INetwork.BeginPing"/>.</summary>
    public enum PingResult : byte
    {
        Answered = 0,
        TimedOut = 1,

        /// <summary>Somebody on the way said that it cannot arrive.</summary>
        Unreachable = 2,
    }

    /// <summary>What a server is for (<see cref="INetwork.ServerAt"/>).</summary>
    public enum ServerKind : byte
    {
        /// <summary>DNS.</summary>
        Names = 0,

        /// <summary>NTP.</summary>
        Time = 1,
    }

    [System.Flags]
    public enum AddressKinds : byte
    {
        V4 = 1,
        V6 = 2,
        Both = V4 | V6,
    }

    /// <summary>What came of <see cref="INetwork.BeginLookup"/>.</summary>
    public enum LookupResult : byte
    {
        Found = 0,

        /// <summary>There is no such name, or it has no address of that kind.</summary>
        NoAddress = 1,

        /// <summary>No server answered, or none could say.</summary>
        NoAnswer = 2,

        /// <summary>No network has named a server for names.</summary>
        NoServer = 3,
    }

    /// <summary>
    /// The Network subsystem (#88, plan §12): the TCP/IP stack. An address is two numbers, its first and its last eight bytes with the first
    /// byte the highest; one of IPv4 is as IPv6 maps it, ::ffff:a.b.c.d. No call waits. A caller with <see cref="ServiceRoles.Subscriber"/>
    /// sees what the interfaces are; only one with <see cref="ServiceRoles.Network"/> reaches the network.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface INetwork
    {
        public const ushort Protocol = 0x001C;

        /// <summary>What <see cref="Watch"/>, <see cref="BeginPing"/>, <see cref="BeginLookup"/>, <see cref="OpenUdp"/> and <see cref="ListenTcp"/> signal.</summary>
        public const ulong SignalBit = 1;

        /// <summary>The longest that a ping may wait.</summary>
        public const uint MaxPingMilliseconds = 60_000;

        /// <summary>What an address takes in the answer of <see cref="EndLookup"/>.</summary>
        public const int AddressBytes = 16;

        /// <summary>By then a lookup has ended.</summary>
        public const uint MaxLookupMilliseconds = 21_000;

        /// <summary>The interface with the lowest number above <paramref name="after"/> (0 to begin); a number is not used twice.</summary>
        /// <param name="hardwareAddress">The first byte in the lowest; 0 for the loopback interface.</param>
        [IpcMethod(1)]
        Status NextInterface(ulong after, out ulong number, out string name, out bool isUp, out ulong hardwareAddress, out uint mtu);

        /// <summary>One of its addresses; not one that is still tried.</summary>
        /// <param name="prefixLength">How many of its bits, 32 or 128, those on the same cable have in common.</param>
        [IpcMethod(2)]
        Status AddressAt(ulong networkInterface, uint index, out ulong high, out ulong low, out uint prefixLength);

        /// <param name="gatewayLow">With <paramref name="gatewayHigh"/>, where it leads; the address 0 when to the cable itself.</param>
        [IpcMethod(3)]
        Status RouteAt(uint index, out ulong networkInterface, out ulong high, out ulong low, out uint prefixLength, out ulong gatewayHigh, out ulong gatewayLow);

        /// <summary>Signals <paramref name="changed"/> whenever an interface, an address, a route or a server comes or goes, instead of this caller's earlier one.</summary>
        [IpcMethod(4)]
        Status Watch(Notification changed);

        /// <summary><paramref name="done"/> is signalled when there is something for <see cref="EndPing"/>, which has to be called within 10 seconds then.</summary>
        /// <returns><see cref="Status.NotFound"/> when there is no way to the address.</returns>
        [IpcMethod(5)]
        Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping);

        /// <summary><see cref="Status.WouldBlock"/> while nothing has come of it.</summary>
        [IpcMethod(6)]
        Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds);

        /// <summary>
        /// A socket, <see cref="IUdpSocket"/>, at one of this machine's addresses or, with the address 0 of either kind, at all of them. It goes
        /// when <paramref name="arrived"/>'s owner does. <see cref="Status.AlreadyExists"/> when the port is in use.
        /// </summary>
        /// <param name="port">0 for one that nobody can guess.</param>
        [IpcMethod(7)]
        Status OpenUdp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint socket, out ushort ownPort);

        /// <summary>
        /// Opens a connection, whose <see cref="ITcpSocket"/> this gives at once; <paramref name="changed"/> says when it is open or has failed. It
        /// ends when that notification's owner does. <see cref="Status.NotFound"/> when there is no way to the address.
        /// </summary>
        [IpcMethod(8)]
        Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket);

        /// <summary>
        /// Lets connections come in, at one of this machine's addresses or, with the address 0 of either kind, at all of them: an
        /// <see cref="ITcpListener"/>, that goes when <paramref name="arrived"/>'s owner does.
        /// </summary>
        /// <param name="port">0 for a random one.</param>
        [IpcMethod(9)]
        Status ListenTcp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint listener, out ushort ownPort);

        /// <summary>A server that a network named (#89): by DHCP, or a router. Nobody has checked who runs it.</summary>
        [IpcMethod(10)]
        Status ServerAt(ServerKind kind, uint index, out ulong networkInterface, out ulong high, out ulong low);

        /// <summary>
        /// Asks for the addresses of a name (#89); <paramref name="done"/> is as with <see cref="BeginPing"/>. The answers of servers are not
        /// authenticated: only what encrypts and checks whom it talks to is safe from a forged one.
        /// </summary>
        /// <returns><see cref="Status.InvalidArgument"/> when it is no name: letters, digits, hyphens and underscores between dots.</returns>
        [IpcMethod(11)]
        Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup);

        /// <summary><see cref="Status.WouldBlock"/> while nothing has come of it.</summary>
        /// <param name="addresses"><see cref="AddressBytes"/> for each, the first byte the highest, the best to try first.</param>
        [IpcMethod(12)]
        Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses);

        /// <summary>
        /// Only for ApiNative (<see cref="ServiceRoles.AppNetwork"/>): the session of an app, an <see cref="IAppNetwork"/>. Another call for the same app gives
        /// the same, with what it may do now; when that is less than before, all that it has open ends.
        /// </summary>
        /// <param name="app">Its number, by which it is told from others.</param>
        /// <param name="access">With whom it may talk, and whether those may begin (#91).</param>
        /// <param name="ports">Where they may, as <see cref="ListenPorts"/> has them.</param>
        /// <param name="life">The session goes when this one's owner does.</param>
        [IpcMethod(13)]
        Status OpenForApp(ulong app, AppAccess access, System.ReadOnlySpan<byte> ports, Notification life, out Endpoint session);

        /// <summary>Only for ApiNative (#91): ends the session of an app, and at once all that it has open.</summary>
        [IpcMethod(14)]
        Status EndApp(ulong app);
    }

    /// <summary>A socket of UDP (#88). Messages can be lost, come twice or in another order, and anybody can send some.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IUdpSocket
    {
        public const ushort Protocol = 0x001D;

        /// <summary>The longest message that goes without a buffer.</summary>
        public const int MaxShortBytes = 1000;

        public const int MaxBytes = 65507;

        /// <summary><see cref="Status.NotFound"/> when there is no way to the address.</summary>
        [IpcMethod(1)]
        Status Send(ulong high, ulong low, ushort port, System.ReadOnlySpan<byte> data);

        /// <summary>
        /// The next message; <see cref="Status.WouldBlock"/> when there is none, <see cref="Status.NoSpace"/> when it is longer than
        /// <see cref="MaxShortBytes"/> and has to be fetched with <see cref="ReceiveLong"/>.
        /// </summary>
        [IpcMethod(2)]
        Status Receive(out ulong high, out ulong low, out ushort port, out byte[] data);

        /// <summary>The same for a message of any length, in a buffer that comes back.</summary>
        [IpcMethod(3)]
        Status SendLong(ulong high, ulong low, ushort port, uint length, MemoryObject buffer, out MemoryObject returned);

        /// <summary>The next message, whatever its length; <see cref="Status.NoSpace"/>, and it stays, when the buffer is too short.</summary>
        [IpcMethod(4)]
        Status ReceiveLong(MemoryObject buffer, out MemoryObject filled, out ulong high, out ulong low, out ushort port, out uint length);

        [IpcMethod(5)]
        Status Close();

        /// <summary>Signals <paramref name="changed"/> from now on, instead of the notification that it was opened with. What happened before may have gone to that one: try again after this (#251).</summary>
        [IpcMethod(6)]
        Status Watch(Notification changed);
    }

    public enum TcpState : byte
    {
        Opening = 0,
        Open = 1,

        /// <summary>Both sides have finished, and everything arrived.</summary>
        Finished = 2,

        /// <summary>It was refused or broken off, or nobody answers.</summary>
        Broken = 3,
    }

    /// <summary>
    /// A connection of TCP (#88): bytes in order, both ways. No call waits. When it is broken, calls give the reason: <see cref="Status.PeerDied"/>
    /// when the other side did it, <see cref="Status.TimedOut"/> when nobody answers, <see cref="Status.NotFound"/> when there is no way there.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface ITcpSocket
    {
        public const ushort Protocol = 0x001E;

        /// <summary>Signalled when there is something to receive, or nothing more will come.</summary>
        public const ulong ReadableBit = 1;

        /// <summary>Signalled when it is open, or there is room again after there was too little.</summary>
        public const ulong WritableBit = 2;

        /// <summary>The most that goes without a buffer.</summary>
        public const int MaxShortBytes = 1000;

        /// <summary>The most that goes with one.</summary>
        public const int MaxLongBytes = 65536;

        /// <summary>Where it stands, and between which addresses it is; the reason as the status when it is broken.</summary>
        [IpcMethod(1)]
        Status GetState(out TcpState state, out ulong ownHigh, out ulong ownLow, out ushort ownPort, out ulong high, out ulong low, out ushort port);

        /// <summary><see cref="Status.WouldBlock"/> when there is no room.</summary>
        /// <param name="taken">How much of it there was room for.</param>
        [IpcMethod(2)]
        Status Send(System.ReadOnlySpan<byte> data, out uint taken);

        /// <summary>What has come; nothing with <see cref="Status.Ok"/> when the other side has finished, <see cref="Status.WouldBlock"/> when nothing is there yet.</summary>
        [IpcMethod(3)]
        Status Receive(out byte[] data);

        /// <summary>The same for more, in a buffer that comes back.</summary>
        [IpcMethod(4)]
        Status SendLong(uint length, MemoryObject buffer, out MemoryObject returned, out uint taken);

        [IpcMethod(5)]
        Status ReceiveLong(MemoryObject buffer, out MemoryObject filled, out uint length);

        /// <summary>Nothing more is sent after what was. The other side can go on.</summary>
        [IpcMethod(6)]
        Status Finish();

        /// <summary>Whether small pieces are sent at once instead of being gathered: for what somebody waits for.</summary>
        [IpcMethod(7)]
        Status SetPrompt(bool isPrompt);

        /// <summary>What was sent still goes out.</summary>
        [IpcMethod(8)]
        Status Close();

        /// <summary>The least and the most seconds for <see cref="SetKeepAlive"/>.</summary>
        public const uint MinKeepAliveSeconds = 10;

        public const uint MaxKeepAliveSeconds = 7 * 24 * 3600;

        /// <summary>
        /// Asks the other side whether it is still there when nothing has come from it for so long (RFC 9293 §3.8.4, #90). It breaks with
        /// <see cref="Status.TimedOut"/> when eight questions get no answer.
        /// </summary>
        /// <param name="idleSeconds">0 to leave it, as it is at first.</param>
        [IpcMethod(9)]
        Status SetKeepAlive(uint idleSeconds);

        /// <summary>Signals <paramref name="changed"/> from now on, instead of the notification that it was opened with. What happened before may have gone to that one: try again after this (#251).</summary>
        [IpcMethod(10)]
        Status Watch(Notification changed);
    }

    /// <summary>A port of TCP where connections come in (#88).</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface ITcpListener
    {
        public const ushort Protocol = 0x001F;

        /// <summary>The next one, an <see cref="ITcpSocket"/> as from <see cref="INetwork.OpenTcp"/>; <see cref="Status.WouldBlock"/> when there is none.</summary>
        [IpcMethod(1)]
        Status Accept(Notification changed, out Endpoint socket);

        /// <summary>Those that nobody accepted are broken off.</summary>
        [IpcMethod(2)]
        Status Close();

        /// <summary>Signals <paramref name="changed"/> from now on, instead of the notification that it was opened with. What happened before may have gone to that one: try again after this (#251).</summary>
        [IpcMethod(3)]
        Status Watch(Notification changed);
    }
}
