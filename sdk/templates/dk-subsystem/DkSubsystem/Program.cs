using DotKernel.Abi;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DkSubsystem
{
    /// <summary>
    /// The subsystem as Init runs it: its first capability is the endpoint to serve, which Init keeps, so its clients'
    /// capabilities outlive a restart. It ends when Init closes that endpoint.
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("no endpoint to serve");
                return 1;
            }

            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new CounterDispatcher(new CounterService()));
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }
    }
}
