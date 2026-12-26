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
        private const ulong StackBytes = 128 * 1024;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var names = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var process = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            if (!endpoint.IsValid || !names.IsValid || !process.IsValid)
            {
                Debug.Print("missing its endpoint, its Name capability or its Process capability");
                return 1;
            }

            Debug.Print("serving");
            var service = new NativeApiService(endpoint, new NameServiceProxy(names), new ProcessServiceProxy(process));
            var dispatcher = new NativeApiDispatcher(service);
            // One for each app that may wait for the disk (#74), besides this one.
            for (var i = 0; i < AppTable.MaxApps; i++)
            {
                if (Thread.Start(() => IpcServer.Serve(endpoint, dispatcher), StackBytes) == null)
                {
                    Debug.Print("there are only " + (i + 1) + " threads to serve with");
                    break;
                }
            }

            var status = IpcServer.Serve(endpoint, dispatcher);
            Debug.Print("stopped");
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
