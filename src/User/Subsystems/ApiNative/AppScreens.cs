#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.ApiNative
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

        public Status Open(ScreenRun run, out Endpoint session)
        {
            session = default;
            if (_display == null)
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

        /// <summary>The system's file dialog comes for this one (#186).</summary>
        public void ExpectFileDialog(ScreenRun run) => _display?.ExpectFileDialog(run.App);

        /// <summary>Whether the person wants it stopped, as it does not answer (#97). Says so once.</summary>
        public bool IsStopWanted(ScreenRun run)
        {
            const ulong atOnce = 1;
            _lock.Enter();
            var isWanted = run.Life.IsValid && run.Life.Wait(atOnce, out var bits) == Status.Ok && (bits & IDisplay.StopBit) != 0;
            _lock.Exit();
            return isWanted;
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
