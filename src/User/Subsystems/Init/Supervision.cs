using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// A subsystem Init supervises (#58, plan §3 P3): a thread waits for it to end; an end Init did not ask for is logged,
    /// and it is restarted on the endpoint Init owns after the shared <see cref="RestartPolicy"/>'s back-off, so its
    /// clients' capabilities stay valid. After too many crashes it is given up on: logged, and for a core component, the
    /// core of the system is lost. The watcher is the one thing that waits for the service's end, so stopping it goes
    /// through <see cref="Stop"/>.
    /// </summary>
    internal sealed class Supervised
    {
        private const ulong EndedBit = 1;
        public const ulong StopWaitNanoseconds = 30_000_000_000;

        private readonly ProcessServiceProxy _process;
        private readonly Func<Supervised, bool> _restart;
        private readonly Action _restarted;
        private RestartPolicy _policy = new RestartPolicy();
        private volatile bool _stopping;
        private volatile bool _done;
        private ulong _lastCode;

        private Supervised(string name, ProcessServiceProxy process, Func<Supervised, bool> restart, Action restarted, bool core)
        {
            Name = name;
            _process = process;
            _restart = restart;
            _restarted = restarted;
            IsCore = core;
        }

        public string Name { get; }

        public bool IsCore { get; }

        /// <summary>Its run through Process (null for Name and Process, which Init starts itself).</summary>
        public ServiceRunInfo Run { get; set; }

        /// <summary>Its run when Init started it itself (Name, Process).</summary>
        public ChildProcess Child { get; set; }

        /// <summary>Its program ends with status 0 when a person asks it to (#149, the shell): not a crash, so it starts again at once, however often.</summary>
        public bool MayExit { get; set; }

        /// <summary>Called when it has ended by itself, before it is started again (#94).</summary>
        public Action Ended { get; set; }

        /// <summary>It ended and stays down.</summary>
        public bool HasEnded => _done;

        /// <summary>How many times it was restarted.</summary>
        public int Restarts { get; private set; }

        /// <summary>Given up on: it stays down.</summary>
        public bool Failed { get; private set; }

        /// <summary>
        /// Watches a service started through Process. <paramref name="restart"/> starts it again (setting <see cref="Run"/>)
        /// and says whether it could; <paramref name="restarted"/>, if given, then rebuilds what depended on it.
        /// </summary>
        public static Supervised Watch(string name, ProcessServiceProxy process, ServiceRunInfo run, Func<Supervised, bool> restart, Action restarted = null,
            bool core = false)
        {
            var supervised = new Supervised(name, process, restart, restarted, core) { Run = run };
            Thread.Start(supervised.Loop);
            return supervised;
        }

        /// <summary>Watches a program Init started itself; <paramref name="restart"/> null means its end is core loss at once.</summary>
        public static Supervised WatchChild(string name, ChildProcess child, Func<Supervised, bool> restart, bool core)
        {
            var supervised = new Supervised(name, null, restart, null, core) { Child = child };
            Thread.Start(supervised.Loop);
            return supervised;
        }

        /// <summary>
        /// Stops it for good: its endpoint is revoked and closed, which ends a service, then the watcher reports its end.
        /// True when it exited with 0. One that has not ended after <paramref name="patience"/> nanoseconds is ended.
        /// </summary>
        public bool Stop(Endpoint endpoint, ulong patience = StopWaitNanoseconds)
        {
            _stopping = true;
            endpoint.Revoke();
            endpoint.Close();
            return HasStopped(patience);
        }

        /// <summary>Stops one that serves nobody for good (#79, the shell): it is ended as it is.</summary>
        public void End()
        {
            _stopping = true;
            Kill();
            HasStopped(StopWaitNanoseconds);
        }

        private bool HasStopped(ulong patience)
        {
            var deadline = Clock.MonotonicNanoseconds + patience;
            while (!_done && Clock.MonotonicNanoseconds < deadline)
                Thread.Sleep(10);
            if (!_done)
            {
                // What comes after it must not find it still at work.
                Debug.Print(Name + " did not end when stopped; ending it");
                Kill();
                return false;
            }

            return !Failed && Program.Report(Name, _lastCode) == Status.Ok;
        }

        /// <summary>
        /// Starts a service that was given up on again, with a fresh policy (#58: an administrator's choice, and how the tests
        /// bring Time back after checking the give-up). False when it is not given up on or does not start.
        /// </summary>
        public bool Revive()
        {
            if (!Failed || IsCore || _stopping || !_restart(this))
                return false;
            _policy = new RestartPolicy();
            Failed = false;
            _done = false;
            Debug.Print("started " + Name + " again after it was given up on");
            _restarted?.Invoke();
            Thread.Start(Loop);
            return true;
        }

        /// <summary>For the supervision tests: ends it as a crash would.</summary>
        public Status Kill() => Child != null ? Child.Kill() : _process.Kill(Run.Id);

        private void Loop()
        {
            while (true)
            {
                var code = WaitForEnd();
                if (_stopping || Shutdown.IsUnderWay)
                {
                    _lastCode = code;
                    _done = true;
                    return;
                }

                Ended?.Invoke();
                if (MayExit && code == 0)
                {
                    if (!_restart(this))
                    {
                        GiveUp(Name + " could not be started again");
                        return;
                    }

                    Restarts++;
                    Debug.Print("restarted " + Name);
                    continue;
                }

                Debug.Print(Name + " ended unexpectedly (" + Describe(code) + ")");
                // Core loss first: Process's end takes every program it started with it, Log among them.
                if (_restart == null)
                {
                    LoseCore(Name + " ended");
                    return;
                }

                SystemLog.CrashReport(Name, _fault);

                if (!_policy.ShouldRestart(Clock.MonotonicNanoseconds, out var delay, out var crashes))
                {
                    GiveUp(Name + " ended " + crashes + " times in a minute");
                    return;
                }

                Thread.Sleep(delay);
                if (_stopping || Shutdown.IsUnderWay || !_restart(this))
                {
                    if (_stopping || Shutdown.IsUnderWay)
                    {
                        _done = true;
                        return;
                    }

                    GiveUp(Name + " could not be started again");
                    return;
                }

                Restarts++;
                Debug.Print("restarted " + Name);
                _restarted?.Invoke();
            }
        }

        private void GiveUp(string reason)
        {
            Failed = true;
            _done = true;
            if (IsCore)
            {
                LoseCore(reason);
                return;
            }

            Debug.Print(reason + "; running without it");
        }

        // Process ended, or Name could not be kept running (#58): the kernel restarts the machine once Init exits so.
        private static void LoseCore(string reason)
        {
            Debug.Print("the core of the system is lost: " + reason + "; the machine must restart");
            CurrentProcess.Exit((int)InitExit.CoreLoss);
        }

        // How it ended, for a crash report (#60).
        private string _fault = "ended";

        private ulong WaitForEnd()
        {
            if (Child != null)
            {
                var waited = Child.Wait(out var code);
                _fault = Fault(Child.EndKind, Child.TrapName, Child.FaultPc, Child.FaultAddress);
                return waited == Status.Ok ? code : ChildProcess.KilledExitCode;
            }

            return WaitForEnd(_process, Run, out _fault);
        }

        /// <summary>Waits until it has ended, and gives its exit status; <paramref name="fault"/> is how it ended, for a crash report.</summary>
        internal static ulong WaitForEnd(ProcessServiceProxy process, ServiceRunInfo run, out string fault)
        {
            ulong bits;
            Status status;
            do
            {
                status = run.Ended.Wait(out bits);
            }
            while (status == Status.Ok && (bits & EndedBit) == 0);
            run.Ended.Close();
            fault = status == Status.Ok && process.ExitRecord(run.Id, out var end, out var trap, out var pc, out var address) == Status.Ok
                ? Fault(end, trap, pc, address) : "ended";
            return status == Status.Ok && process.ExitStatus(run.Id, out var exit) == Status.Ok ? exit : ChildProcess.KilledExitCode;
        }

        private static string Fault(byte end, string trap, ulong pc, ulong address) =>
            end == 2 ? trap + " at pc 0x" + Hex(pc) + (address != 0 ? ", address 0x" + Hex(address) : string.Empty)
            : end == 3 ? "killed" : "exited";

        private static string Hex(ulong value)
        {
            var digits = new char[16];
            for (var i = 15; i >= 0; i--, value >>= 4)
                digits[i] = "0123456789abcdef"[(int)(value & 0xF)];
            return new string(digits);
        }

        private static string Describe(ulong code) => code == ChildProcess.KilledExitCode ? "killed" : "status " + code.ToString();
    }

    /// <summary>A service started through Process: its name, its id there and what Process signals when it ends.</summary>
    internal sealed class ServiceRunInfo
    {
        public ServiceRunInfo(string name, ulong id, Notification ended)
        {
            Name = name;
            Id = id;
            Ended = ended;
        }

        public string Name { get; }

        public ulong Id { get; }

        public Notification Ended { get; }

        /// <summary>For <see cref="OnDemand"/>: what goes with it.</summary>
        public Action WhenOver { get; set; }
    }
}
