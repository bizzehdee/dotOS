using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.PackageSubsystem
{
    /// <summary>
    /// The Package subsystem (#78, plan §14.4): serves <see cref="IPackages"/> on the endpoint that Init gave it until Init closes it. It also holds
    /// FileSystem as <c>/Apps</c> and as <c>/Data</c>, and its Log writer.
    /// </summary>
    internal static class Program
    {
        private static int Main()
        {
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var apps = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var data = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var log = new LogProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3)));
            if (!endpoint.IsValid || !apps.IsValid || !data.IsValid)
            {
                Debug.Print("no endpoint or files");
                return 1;
            }

            Debug.Print("serving");
            var service = new PackageService(key => new PackageStore(new OpenedDirectory(apps), new OpenedDirectory(data), key, Platform.Architecture),
                new PackageInbox(new OpenedDirectory(apps)), what => log.Audit(what));
            var status = IpcServer.Serve(endpoint, new PackagesDispatcher(service));
            Debug.Print("stopped");
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }
    }
}
