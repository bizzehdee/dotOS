using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.PowerSubsystem
{
    /// <summary>
    /// The Power subsystem (#79, plan §13). Init gives it its endpoint, Device without a role, for the power button and the thermal zones, and
    /// a notification of Init's to signal, and its settings (#102). It can end nothing itself, and holds no hardware.
    /// </summary>
    internal static class Program
    {
        // Devices come late, and their drivers can be restarted.
        private const ulong LookAgainNanoseconds = 5_000_000_000;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var device = new DeviceManagerProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            var init = new Notification(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var settings = new ConfigProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3)));
            var changed = Notification.Create(out var status);
            if (status != Status.Ok)
                return 1;
            var service = new PowerService(request => init.Signal(request == PowerRequest.Restart ? IPower.RestartBit : IPower.TurnOffBit),
                (cpu, request) => init.Signal(CpuRequestBits.Pack(cpu, request)), () => Clock.MonotonicNanoseconds,
                profile => settings.Set(OwnerSettings.Profile, PowerProfiles.NameOf(profile)), () => init.Signal(IPower.ProfileBit),
                () => init.Signal(IPower.SuspendBit));
            var watcher = new FirmwareWatcher(service, name => device.OpenSession(name, out var session) == Status.Ok ? session : default,
                session => new ButtonProxy(session), session => new ThermalZoneProxy(session), () => changed.ForSignalling(out _), session => session.Close(), line => Debug.Print(line));
            if (Thread.Start(() => Follow(watcher, changed)) == null)
                Debug.Print("no thread to follow the power button and the temperatures with");
            if (Thread.Start(() => FollowSettings(service, settings)) == null)
                Debug.Print("no thread to follow the settings with");
            Debug.Print("serving");
            status = IpcServer.Serve(endpoint, new PowerDispatcher(service));
            Debug.Print("stopped");
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        // Read now, and after each change: by Settings, by the shell through this program, or from the disk once it is there.
        private static void FollowSettings(PowerService service, ConfigProxy settings)
        {
            var changed = Notification.Create(out var created);
            if (created != Status.Ok || settings.Watch(changed.ForSignalling(out _)) != Status.Ok)
                return;
            while (true)
            {
                if (settings.Get(OwnerSettings.Profile, out var name) == Status.Ok)
                {
                    if (PowerProfiles.TryFind(name, out var profile))
                        service.UseProfile(profile);
                    else
                        Debug.Print("there is no power profile " + name);
                }

                if (changed.Wait(out _) != Status.Ok)
                    return;
            }
        }

        private static void Follow(FirmwareWatcher watcher, Notification changed)
        {
            while (true)
            {
                watcher.Look();
                changed.Wait(LookAgainNanoseconds, out _);
            }
        }
    }
}
