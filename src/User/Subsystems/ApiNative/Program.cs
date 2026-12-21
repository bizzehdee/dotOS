using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ApiNative
{
    /// <summary>
    /// The Native API subsystem (#49): serves <see cref="INativeApi"/> on the endpoint Init gave it (its first grant:
    /// Receive, Send, Duplicate and Transfer, to badge each app's), with a delegator's Name capability (its second) to mint
    /// app identities and a Process capability (its third, #56) to start apps through, until Init closes the endpoint.
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("api-native: holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var names = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var process = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            if (!endpoint.IsValid || !names.IsValid || !process.IsValid)
            {
                Debug.Print("api-native: missing its endpoint, its Name capability or its Process capability");
                return 1;
            }

            Debug.Print("api-native: serving");
            var service = new NativeApiService(endpoint, new NameServiceProxy(names), new ProcessServiceProxy(process));
            var status = IpcServer.Serve(endpoint, new NativeApiDispatcher(service));
            Debug.Print("api-native: stopped");
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }
    }
}
