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
            Debug.Print("config: holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("config: no endpoint to serve");
                return 1;
            }

            Debug.Print("config: serving");
            var status = IpcServer.Serve(endpoint, new ConfigDispatcher(new ConfigService(endpoint)));
            Debug.Print("config: stopped");
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }
    }
}
