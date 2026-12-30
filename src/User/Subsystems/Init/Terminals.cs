using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// The Terminals (#99): each is a program with a window, and a shell that has it for a console. Terminal has none of the shell's rights. They end together: the window closes
    /// when the shell has ended, and the shell is ended when the window has. The endpoint between them is made for each anew, so that whoever is left of an earlier one writes
    /// into no other window.
    /// </summary>
    internal sealed class Terminals
    {
        private readonly ProcessServiceProxy _process;
        private readonly NativeApiProxy _api;
        private readonly Func<uint, Endpoint, Notification, ServiceRunInfo> _startTerminal;
        private readonly Func<uint, Endpoint, ServiceRunInfo> _startShell;
        private readonly Endpoint[] _consoles = new Endpoint[SystemPrograms.MostTerminals];        // for ApiNative; none can receive
        private Lock _lock = new Lock();

        public Terminals(ProcessServiceProxy process, NativeApiProxy api, Func<uint, Endpoint, Notification, ServiceRunInfo> startTerminal, Func<uint, Endpoint, ServiceRunInfo> startShell)
        {
            _process = process;
            _api = api;
            _startTerminal = startTerminal;
            _startShell = startShell;
        }

        /// <summary>The one with this number, which is not there now; null when it could not be started.</summary>
        public ServiceRunInfo Start(uint number)
        {
            var endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return null;
            var shellEnded = Notification.Create(out status);
            var terminal = status == Status.Ok ? _startTerminal(number, endpoint, shellEnded) : null;
            var console = terminal == null ? default : endpoint.ForLending(0, out status);
            // Only Terminal may receive on it from now on: who calls it once that is gone hears so.
            endpoint.Close();
            if (terminal == null)
            {
                if (shellEnded.IsValid)
                    shellEnded.Close();
                return null;
            }

            _lock.Enter();
            _consoles[number] = console;
            Give(number);
            _lock.Exit();
            var shell = status == Status.Ok ? _startShell(number, console) : null;
            var run = new ShellRun(_process, shell, shellEnded);
            if (shell == null || Thread.Start(run.Watch) == null)
                run.Fail();
            terminal.WhenOver = () =>
            {
                run.End();
                _lock.Enter();
                _consoles[number].Close();
                _consoles[number] = default;
                _lock.Exit();
            };
            return terminal;
        }

        /// <summary>ApiNative was started again, and knows of none.</summary>
        public void GiveAll()
        {
            _lock.Enter();
            for (uint i = 0; i < _consoles.Length; i++)
                Give(i);
            _lock.Exit();
        }

        private void Give(uint number)
        {
            if (!_consoles[number].IsValid)
                return;
            var copy = _consoles[number].ForLending(0, out var status);
            if (status == Status.Ok)
            {
                status = _api.UseTerminal(number, copy);
                copy.Close();
            }

            if (status != Status.Ok)
                Debug.Print("api-native does not know terminal " + number.ToString() + ": " + ((ulong)status).ToString());
        }

        private sealed class ShellRun
        {
            private readonly ProcessServiceProxy _process;
            private readonly ServiceRunInfo _shell;
            private readonly Notification _ended;
            private volatile bool _isUnwanted;

            public ShellRun(ProcessServiceProxy process, ServiceRunInfo shell, Notification ended)
            {
                _process = process;
                _shell = shell;
                _ended = ended;
            }

            public void Watch()
            {
                var code = Supervised.WaitForEnd(_process, _shell, out var fault);
                if (_isUnwanted)
                    return;
                if (code == 0)
                {
                    _ended.Signal(SystemPrograms.ShellEndedBit);
                    return;
                }

                Fail();
                Debug.Print("a terminal's shell ended unexpectedly");
                SystemLog.CrashReport(_shell.Name, fault);
            }

            public void Fail() => _ended.Signal(SystemPrograms.ShellFailedBit);

            /// <summary>The window is gone.</summary>
            public void End()
            {
                _isUnwanted = true;
                if (_shell != null)
                    _process.Kill(_shell.Id);
            }
        }
    }
}
