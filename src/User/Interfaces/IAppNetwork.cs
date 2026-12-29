using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The network as an app reaches it (#90): outwards only, and without seeing what this machine has for cards and addresses. Each app has a session of
    /// its own (<see cref="INetwork.OpenForApp"/>), and everything that it opens counts for that. Addresses are as <see cref="INetwork"/> has them;
    /// no call waits.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IAppNetwork
    {
        public const ushort Protocol = 0x0020;

        /// <summary>As <see cref="INetwork.OpenTcp"/>; <see cref="Status.QuotaExceeded"/> when the app has as many as it may.</summary>
        [IpcMethod(1)]
        Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket);

        /// <summary>
        /// An <see cref="IUdpSocket"/> at a random port, which only gets messages from where the app has sent one to: the last 32 addresses and ports.
        /// It goes when <paramref name="arrived"/>'s owner does.
        /// </summary>
        [IpcMethod(2)]
        Status OpenUdp(Notification arrived, out Endpoint socket);

        /// <summary>As <see cref="INetwork.BeginLookup"/>.</summary>
        [IpcMethod(3)]
        Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup);

        /// <summary>As <see cref="INetwork.EndLookup"/>.</summary>
        [IpcMethod(4)]
        Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses);
    }
}
