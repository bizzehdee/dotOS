#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>The thread that takes the first display Device publishes (#94), and takes it again when it, its driver or Device was started again.</summary>
    internal sealed class ScreenFollower
    {
        // Device tells of each change; this is for a Device that was restarted and has forgotten who to tell.
        private const ulong LookAgainNanoseconds = 5_000_000_000;

        private readonly DeviceManagerProxy _devices;
        private readonly Scene _scene;
        private readonly ulong _maxPixels;
        private readonly Notification _changed;
        private ulong _publication;
        private bool _wasShown;

        private ScreenFollower(DeviceManagerProxy devices, Scene scene, ulong maxPixels, Notification changed)
        {
            _devices = devices;
            _scene = scene;
            _maxPixels = maxPixels;
            _changed = changed;
        }

        public static bool Start(Endpoint devices, Scene scene, ulong maxPixels)
        {
            var changed = Notification.Create(out var status);
            return status == Status.Ok && Thread.Start(new ScreenFollower(new DeviceManagerProxy(devices), scene, maxPixels, changed).Follow) != null;
        }

        private void Follow()
        {
            while (true)
            {
                var signaller = _changed.ForSignalling(out var status);
                if (status == Status.Ok)
                {
                    _devices.WatchPublished(signaller);
                    signaller.Close();
                }

                while (_changed.Wait(LookAgainNanoseconds, out _) == Status.Ok)
                    Look();
                Look();
            }
        }

        private void Look()
        {
            if (_devices.NextPublished(0, out var name, out var publication, out _, out var isLeaving) != Status.Ok || isLeaving)
                return;
            // One that cannot be shown is not asked again and again.
            if (publication == _publication && (_scene.HasScreen || !_wasShown))
                return;
            if (_devices.OpenSession(name, out var session) != Status.Ok)
                return;
            _publication = publication;
            var screen = Framebuffer.Open(new DisplayDeviceProxy(session), _maxPixels, out var problem);
            session.Close();
            _wasShown = screen != null;
            if (screen != null)
                _scene.Show(screen);
            Debug.Print(screen != null ? "showing on " + name + ", " + screen.Width.ToString() + "x" + screen.Height.ToString() : name + " cannot be shown on: " + problem);
        }
    }
}
