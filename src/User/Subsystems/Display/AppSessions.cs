#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// Windows for apps (#95), on an endpoint of its own: the badge of each caller is the app that ApiNative named. An app's windows are there for as long as ApiNative keeps
    /// the notification that it gave with it.
    /// </summary>
    internal sealed class AppSessions : IAppDisplay
    {
        private const ulong SweepMilliseconds = 250;
        private const int Threads = 2;

        private readonly Scene _scene;
        private readonly Endpoint _endpoint;

        private AppSessions(Scene scene, Endpoint endpoint)
        {
            _scene = scene;
            _endpoint = endpoint;
        }

        /// <summary>Null when it cannot be served.</summary>
        public static AppSessions? Start(Scene scene)
        {
            var endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return null;
            var sessions = new AppSessions(scene, endpoint);
            var dispatcher = new AppDisplayDispatcher(sessions);
            var ok = Thread.Start(sessions.Sweep) != null;
            for (var i = 0; i < Threads; i++)
                ok = ok && Thread.Start(() => IpcServer.Serve(endpoint, dispatcher)) != null;
            return ok ? sessions : null;
        }

        /// <summary>A capability to the session of an app. <paramref name="life"/> is this one's from now on.</summary>
        public Status OpenForApp(ulong app, string name, Notification life, out Endpoint session)
        {
            session = default;
            var desktop = _scene.Enter();
            var status = app == 0 || name == null ? Status.InvalidArgument : desktop == null ? Status.WouldBlock : Status.Ok;
            if (status == Status.Ok)
                session = _endpoint.ForSending(app, out status);
            if (status == Status.Ok)
                desktop!.OpenApp(app, name!, life);
            _scene.Leave();
            if (status != Status.Ok)
                life.Close();
            return status;
        }

        public Status ScreenSize(out uint width, out uint height) => _scene.TryGetSize(out width, out height) ? Status.Ok : Status.NotFound;

        public Status Open(string title, WindowKind kind, Notification changed, out ulong window)
        {
            window = 0;
            var status = _scene.Enter()?.Open(IpcServer.CallerBadge, title, kind, changed, out window) ?? Status.PeerDied;
            _scene.Leave();
            if (status != Status.Ok)
                changed.Close();
            return status;
        }

        public Status Close(ulong window)
        {
            var status = _scene.Enter()?.Close(IpcServer.CallerBadge, window) ?? Status.PeerDied;
            _scene.Leave();
            return status;
        }

        public Status SetTitle(ulong window, string title)
        {
            var status = _scene.Enter()?.SetTitle(IpcServer.CallerBadge, window, title) ?? Status.PeerDied;
            _scene.Leave();
            return status;
        }

        public Status Move(ulong window, int x, int y)
        {
            var status = _scene.Enter()?.Move(IpcServer.CallerBadge, window, x, y) ?? Status.PeerDied;
            _scene.Leave();
            return status;
        }

        public Status Present(ulong window, MemoryObject buffer, uint width, uint height, ReadOnlySpan<byte> areas, out MemoryObject replaced)
        {
            // Mapped before anybody has to wait for it.
            replaced = default;
            var opened = PageBuffer.Open(buffer, out var status);
            if (opened == null)
            {
                buffer.Close();
                return status;
            }

            PageBuffer? old = null;
            status = _scene.Enter()?.Present(IpcServer.CallerBadge, window, opened, width, height, areas, out old) ?? Status.PeerDied;
            _scene.Leave();
            var back = status == Status.Ok ? old : opened;
            if (back != null)
            {
                replaced = back.Detach();
                // The reply moves it. When the app has no room for it, it is still here, and goes.
                IpcServer.ReleaseAfterReply(replaced.Handle);
            }

            return status;
        }

        public Status NextEvent(ulong window, out WindowEventKind kind, out KeyCode code, out Modifiers modifiers, out char character, out int x, out int y, out byte button)
        {
            var value = default(WindowEvent);
            var status = _scene.Enter()?.NextEvent(IpcServer.CallerBadge, window, out value) ?? Status.PeerDied;
            _scene.Leave();
            kind = value.Kind;
            code = value.Code;
            modifiers = value.Modifiers;
            character = value.Character;
            x = value.X;
            y = value.Y;
            button = value.Button;
            return status;
        }

        // Nobody says when an app ends: what it was given with is gone then.
        private void Sweep()
        {
            while (true)
            {
                Thread.Sleep(SweepMilliseconds);
                _scene.Enter()?.Sweep();
                _scene.Leave();
            }
        }
    }
}
