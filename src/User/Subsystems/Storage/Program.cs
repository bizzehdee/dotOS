using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.StorageSubsystem
{
    /// <summary>The Storage subsystem (#71): serves <see cref="IStorage"/> on the endpoint Init gave it until Init closes it.</summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var devices = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var service = endpoint.IsValid && devices.IsValid ? StorageService.Start(devices, new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2))) : null;
            if (service == null)
            {
                Debug.Print("no endpoint to serve, no Device, or no threads");
                return 1;
            }

            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new StorageDispatcher(service));
            service.FlushAll();
            Debug.Print("stopped");

            // Its other threads wait for ever, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
