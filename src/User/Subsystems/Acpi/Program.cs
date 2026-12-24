using DotKernel.Abi;
using DotKernel.Hardware;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>The ACPI subsystem (#62): serves <see cref="IAcpi"/> on the endpoint Init gave it until Init closes it.</summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59): no hardware, only the kernel's checked access to it (#63).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("no endpoint to serve");
                return 1;
            }

            var regions = new FirmwareRegions(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var service = AcpiService.Create(regions, new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2)));
            if (service == null)
            {
                Debug.Print("no notification or thread");
                return 1;
            }

            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new AcpiDispatcher(service));
            Debug.Print("stopped");

            // The firmware's methods may still run on their thread, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
