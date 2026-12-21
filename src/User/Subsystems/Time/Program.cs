using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.TimeSubsystem
{
    /// <summary>The Time subsystem (#56): serves <see cref="ITime"/> on the endpoint Init gave it until Init closes it.</summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("time: holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("time: no endpoint to serve");
                return 1;
            }

            Debug.Print("time: serving");
            var status = IpcServer.Serve(endpoint, new TimeDispatcher(new TimeService()));
            Debug.Print("time: stopped");
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }
    }
}
