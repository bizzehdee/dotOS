using DotKernel.Abi;
using DotKernel.Hardware;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ConsoleSubsystem
{
    /// <summary>
    /// The Console subsystem (#56): follows Input through the subscriber capability Init gave it (its second grant), and
    /// serves <see cref="IConsole"/> on its endpoint (its first) until Init closes it. Its third grant is its Log writer; in a
    /// normal boot its fourth is the kernel's serial port (#149).
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var input = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var log = InitialHandles.Get(InitialHandles.FirstGrant + 2);
            var serial = new SerialConsole(InitialHandles.Get(InitialHandles.FirstGrant + 3));
            var service = new ConsoleService(log == 0 ? null : new LogProxy(new Endpoint(log)), serial);
            if (!endpoint.IsValid || !input.IsValid || !service.TryFollow(new InputProxy(input)))
            {
                Debug.Print("no endpoint to serve, or Input could not be followed");
                return 1;
            }

            // One waits while a trusted prompt is up, and the keys that answer it can come through the other (#94).
            var dispatcher = new ConsoleDispatcher(service);
            if (Thread.Start(() => IpcServer.Serve(endpoint, dispatcher)) == null)
            {
                Debug.Print("no thread");
                return 1;
            }

            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, dispatcher);
            Debug.Print("stopped");

            // Its helper threads wait for ever, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
