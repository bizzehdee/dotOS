using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ProcessSubsystem
{
    /// <summary>
    /// The Process subsystem (#56): serves <see cref="IProcessService"/> on the endpoint Init gave it (its first grant,
    /// Receive) until Init closes the endpoint.
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("process: holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("process: no endpoint to serve");
                return 1;
            }

            Debug.Print("process: serving");
            var status = IpcServer.Serve(endpoint, new ProcessServiceDispatcher(new ProcessService()));
            Debug.Print("process: stopped");

            // A watcher thread per running child would keep the process alive: end it as a whole.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
