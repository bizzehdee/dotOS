using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Name
{
    /// <summary>
    /// The Name subsystem (#48): serves <see cref="INameService"/> on the endpoint Init gave it (its first grant: Receive,
    /// and since #49 Send, Duplicate and Transfer, to mint identities) until the endpoint closes, which is how Init stops
    /// it.
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("name: holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("name: no endpoint to serve");
                return 1;
            }

            Debug.Print("name: serving");
            var status = IpcServer.Serve(endpoint, new NameServiceDispatcher(new NameService(endpoint)));
            Debug.Print("name: stopped");

            // Init stops Name by revoking its capability and closing the endpoint: the receive ends with PeerDied, or, if
            // the revocation came first, finds the handle gone.
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }
    }
}
