using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DeviceSubsystem
{
    /// <summary>
    /// The Device subsystem (#51). Its grants from Init: its endpoint (Receive, Send, Duplicate and Transfer, to badge each
    /// driver instance's capability) and a Process capability. Init then hands it the driver packages
    /// (<see cref="IDeviceManager.UsePackages"/>). It serves <see cref="IDeviceManager"/> until Init closes its endpoint.
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var process = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var workReady = Notification.Create(out var created);
            if (!endpoint.IsValid || !process.IsValid || created != Status.Ok)
            {
                Debug.Print("device: missing its endpoint or its Process capability");
                return 1;
            }

            Debug.Print("device: serving");
            var service = new DeviceService(new ProcessServiceProxy(process), endpoint, workReady);
            var status = IpcServer.Serve(endpoint, new DeviceManagerDispatcher(service));
            service.StopAll();
            Debug.Print("device: stopped");

            // The worker and the watchers wait for ever: end the process as a whole.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
