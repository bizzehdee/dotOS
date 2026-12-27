using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DeviceSubsystem
{
    /// <summary>
    /// The Device subsystem (#51). Its grants from Init: its endpoint (Receive, Send, Duplicate and Transfer, to badge each
    /// driver instance's capability), a Process capability, and the hardware root (#52), which it carves bus drivers'
    /// children's resources from; then its Log writer, its Config delegator, and the drivers on the disk, to read (#80). Init then hands it the driver packages
    /// (<see cref="IDeviceManager.UsePackages"/>). It serves <see cref="IDeviceManager"/> until Init closes its endpoint.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var process = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var root = new Hardware.HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var workReady = Notification.Create(out var created);
            if (!endpoint.IsValid || !process.IsValid || created != Status.Ok)
            {
                Debug.Print("missing its endpoint or its Process capability");
                return 1;
            }

            // How many Devices there were before this one (#161).
            if (args.Length == 0 || !ulong.TryParse(args[0], out var before))
                before = 0;
            Debug.Print("serving");
            var log = InitialHandles.Get(InitialHandles.FirstGrant + 3);
            var config = InitialHandles.Get(InitialHandles.FirstGrant + 4);
            var service = new DeviceService(new ProcessServiceProxy(process), endpoint, workReady, root, before,
                log == 0 ? null : new LogProxy(new Endpoint(log)), config == 0 ? null : new ConfigProxy(new Endpoint(config)),
                new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 5)));
            var status = IpcServer.Serve(endpoint, new DeviceManagerDispatcher(service));
            service.StopAll();
            Debug.Print("stopped");

            // The worker and the watchers wait for ever: end the process as a whole.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
