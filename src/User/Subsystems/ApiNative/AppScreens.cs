#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ApiNative
{
    /// <summary>One run of an app, as far as windows go.</summary>
    internal sealed class ScreenRun
    {
        public ScreenRun(ulong app, string name)
        {
            App = app;
            Name = name;
        }

        public ulong App { get; }

        public string Name { get; }

        /// <summary>Its windows are there for as long as this. This and the next under the lock of <see cref="AppScreens"/>.</summary>
        public Notification Life { get; set; }

        /// <summary>How often it ended.</summary>
        public int Ends { get; set; }
    }

    /// <summary>Windows for the apps whose manifests ask for them (#95). There are none before Init has given Display, as on a machine without a screen.</summary>
    internal sealed class AppScreens
    {
        private readonly Lock _lock = new Lock();
        private IDisplay? _display;

        /// <summary>Once; false when it was done already.</summary>
        public bool Use(IDisplay display)
        {
            _lock.Enter();
            var isFirst = _display == null;
            _display ??= display;
            _lock.Exit();
            return isFirst;
        }

        public Status Open(ScreenRun run, AppManifest manifest, out Endpoint session)
        {
            session = default;
            if ((manifest.Services & AppServices.Windows) == 0 || _display == null)
                return Status.NotFound;
            // One of its own for each call, so that none has to wait for another while Display starts again.
            var life = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            _lock.Enter();
            var ends = run.Ends;
            _lock.Exit();
            var signaller = life.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = _display.OpenForApp(run.App, run.Name, signaller, out session);
                signaller.Close();
            }

            _lock.Enter();
            // It may have ended meanwhile, and nobody closed this for it.
            var isKept = status == Status.Ok && run.Ends == ends;
            var old = isKept ? run.Life : life;
            if (isKept)
                run.Life = life;
            _lock.Exit();
            if (old.IsValid)
                old.Close();
            return status;
        }

        /// <summary>The app has ended, and its windows go.</summary>
        public void End(ScreenRun run)
        {
            _lock.Enter();
            var life = run.Life;
            run.Life = default;
            run.Ends++;
            _lock.Exit();
            if (life.IsValid)
                life.Close();
        }
    }
}
