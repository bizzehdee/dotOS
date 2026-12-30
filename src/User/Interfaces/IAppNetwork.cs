using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>
    /// The network as an app reaches it (#90), as far as its manifest and the owner allow (#91), and without seeing what this machine has for cards and addresses. Each app has a session of
    /// its own (<see cref="INetwork.OpenForApp"/>), and everything that it opens counts for that. Addresses are as <see cref="INetwork"/> has them;
    /// no call waits.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IAppNetwork
    {
        public const ushort Protocol = 0x0020;

        /// <summary>As <see cref="INetwork.OpenTcp"/>; <see cref="Status.MissingRights"/> when the app may not talk to that address, <see cref="Status.QuotaExceeded"/> when the app has as many as it may.</summary>
        [IpcMethod(1)]
        Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket);

        /// <summary>
        /// An <see cref="IUdpSocket"/> at a random port, which only gets messages from where the app has sent one to: the last 32 addresses and ports.
        /// It goes when <paramref name="arrived"/>'s owner does.
        /// </summary>
        [IpcMethod(2)]
        Status OpenUdp(Notification arrived, out Endpoint socket);

        /// <summary>As <see cref="INetwork.BeginLookup"/>. Without the internet only for this machine itself, as a question leaves the local network.</summary>
        [IpcMethod(3)]
        Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup);

        /// <summary>As <see cref="INetwork.EndLookup"/>.</summary>
        [IpcMethod(4)]
        Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses);

        /// <summary>
        /// An <see cref="ITcpListener"/> at a port of the manifest's; <see cref="Status.MissingRights"/> for others and before the owner agreed
        /// (<see cref="INativeApi.AllowListening"/>). Only connections from where the app may talk to come in.
        /// </summary>
        [IpcMethod(5)]
        Status ListenTcp(ushort port, Notification arrived, out Endpoint listener);

        /// <summary>The same for UDP: an <see cref="IUdpSocket"/> to which others can write first.</summary>
        [IpcMethod(6)]
        Status ListenUdp(ushort port, Notification arrived, out Endpoint socket);

        /// <summary>
        /// As <see cref="INetwork.BeginPing"/> (#228); <see cref="Status.MissingRights"/> when the app may not talk to that address, <see cref="Status.QuotaExceeded"/> when the
        /// app has as many as it may.
        /// </summary>
        [IpcMethod(7)]
        Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping);

        /// <summary>As <see cref="INetwork.EndPing"/>.</summary>
        [IpcMethod(8)]
        Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds);
    }
}
