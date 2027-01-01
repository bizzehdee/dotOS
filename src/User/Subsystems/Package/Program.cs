using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.PackageSubsystem
{
    /// <summary>
    /// The Package subsystem (#78, plan §14.4): serves <see cref="IPackages"/> on the endpoint that Init gave it until Init closes it. It also holds
    /// FileSystem as <c>/Apps</c>, as <c>/Data</c> and as <c>/System/Drivers</c>, its Log writer, Device as the one who brings drivers (#80), and
    /// FileSystem as <c>/EFI</c> where the machine starts from there (#166).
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
            var drivers = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 4));
            var device = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 5));
            var boot = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 6));
            if (!endpoint.IsValid || !apps.IsValid || !data.IsValid)
            {
                Debug.Print("no endpoint or files");
                return 1;
            }

            Debug.Print("serving");
            var service = new PackageService(key => new PackageStore(new OpenedDirectory(apps), new OpenedDirectory(data), key, Platform.Architecture),
                key => new SystemStore(boot.IsValid ? new OpenedDirectory(boot) : null, key),
                new DriverStore(new OpenedDirectory(drivers), new DeviceSide(new DeviceManagerProxy(device)), Platform.Architecture), new PackageInbox(new OpenedDirectory(apps)),
                new TrustStore(new OpenedDirectory(apps)), new RepositoryList(new OpenedDirectory(apps)), what => log.Audit(what));
            var status = IpcServer.Serve(endpoint, new PackagesDispatcher(service));
            Debug.Print("stopped");
            return status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1;
        }

        private sealed class DeviceSide : IDriverUser
        {
            private readonly DeviceManagerProxy _device;

            public DeviceSide(DeviceManagerProxy device) => _device = device;

            public Status Check(string name, MemoryObject archive, bool anyVersion, out string problem) => _device.CheckDriver(name, archive, anyVersion, out problem);

            public Status Use(string name, MemoryObject archive, bool reload, out string problem) => _device.UseDriver(name, archive, reload, out problem);

            public Status Installed(string name, out string version, out bool isPartOfSystem) => _device.InstalledDriver(name, out version, out isPartOfSystem);
        }
    }
}
