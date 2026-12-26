using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ConfigSubsystem
{
    /// <summary>The Config subsystem (#60, plan §14.2): serves <see cref="IConfig"/> on the endpoint Init gave it until Init closes it.</summary>
    internal static class Program
    {
        private static int Main()
        {
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("no endpoint to serve");
                return 1;
            }

            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new ConfigDispatcher(new ConfigService(endpoint, new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)))));
            Debug.Print("stopped");
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);       // whatever the disk's thread waits for
            return 1;
        }
    }
}
