using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ApiNative
{
    /// <summary>
    /// The Native API subsystem (#49): serves <see cref="INativeApi"/> on the endpoint Init gave it (its first grant:
    /// Receive, Send, Duplicate and Transfer, to badge each app's), with a delegator's Name capability (its second) to mint
    /// app identities, until Init closes the endpoint.
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var names = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            if (!endpoint.IsValid || !names.IsValid)
            {
                Debug.Print("api-native: missing its endpoint or its Name capability");
                return 1;
            }

            Debug.Print("api-native: serving");
            var status = IpcServer.Serve(endpoint, new NativeApiDispatcher(new NativeApiService(endpoint, new NameServiceProxy(names))));
            Debug.Print("api-native: stopped");
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }
    }
}
