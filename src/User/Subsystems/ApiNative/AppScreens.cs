#nullable enable
using System.Collections.Generic;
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

        /// <summary>Its windows are there for as long as this. This and those that follow under the lock of <see cref="AppScreens"/>.</summary>
        public Notification Life { get; set; }

        /// <summary>Hears when Display or the file dialog was started again (#218).</summary>
        public Notification Returned { get; set; }

        /// <summary>How often it ended.</summary>
        public int Ends { get; set; }
    }

    /// <summary>Windows for the apps whose manifests ask for them (#95). There are none before Init has given Display, as on a machine without a screen.</summary>
    internal sealed class AppScreens
    {
        private Lock _lock = new Lock();
        private readonly List<ScreenRun> _watching = new List<ScreenRun>();             // whose Returned is valid; under the lock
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

        /// <param name="returned">This one's from now on.</param>
        public Status Open(ScreenRun run, Notification returned, out Endpoint session)
        {
            session = default;
            if (_display == null)
            {
                returned.Close();
                return Status.NotFound;
            }

            // Before the session is made, so that no Display is missed.
            Watch(run, returned);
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
            var isOver = run.Ends != ends;
            _lock.Exit();
            if (isOver)
                End(run);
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
            var returned = run.Returned;
            run.Life = run.Returned = default;
            run.Ends++;
            _watching.Remove(run);
            _lock.Exit();
            if (life.IsValid)
                life.Close();
            if (returned.IsValid)
                returned.Close();
        }

        /// <summary>Tells all that have windows that Display or the file dialog was started again.</summary>
        public void TellReturned()
        {
            _lock.Enter();
            foreach (var run in _watching)
                run.Returned.Signal(INativeApi.ReturnedBit);
            _lock.Exit();
        }

        private void Watch(ScreenRun run, Notification returned)
        {
            _lock.Enter();
            var old = run.Returned;
            run.Returned = returned;
            if (!_watching.Contains(run))
                _watching.Add(run);
            _lock.Exit();
            if (old.IsValid)
                old.Close();
        }
    }
}
