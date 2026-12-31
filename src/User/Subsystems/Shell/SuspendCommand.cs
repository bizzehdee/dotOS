#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.ShellSubsystem
{
    /// <summary>The shell's <c>power suspend</c> (#109): asks Power, and says what came of it once the machine is awake again.</summary>
    internal sealed class SuspendCommand
    {
        // Longer than Init gives the drivers. While the machine sleeps the shell counts nothing.
        private const int Looks = 6_000;

        private readonly IPower? _power;
        private readonly Action<string> _writeLine;
        private readonly Action _pause;

        /// <param name="power">Null in a system without Power.</param>
        /// <param name="pause">Waits 50 ms.</param>
        public SuspendCommand(IPower? power, Action<string> writeLine, Action pause)
        {
            _power = power;
            _writeLine = writeLine;
            _pause = pause;
        }

        public void Run()
        {
            var refusedBy = string.Empty;
            var status = _power == null ? Status.PeerDied : _power.Suspend();
            if (_power != null && status == Status.Ok)
            {
                _writeLine("suspending");
                status = Status.WouldBlock;
                for (var i = 0; i < Looks && status == Status.WouldBlock; i++)
                {
                    _pause();
                    status = _power.SuspendAnswer(out refusedBy);
                }

                if (status == Status.WouldBlock)
                    status = Status.TimedOut;
            }

            _writeLine(refusedBy.Length != 0 ? "the machine was not suspended: " + refusedBy + " (status " + ((ulong)status).ToString() + ")" : Describe(status));
        }

        private static string Describe(Status status) => status switch
        {
            Status.Ok => "the machine is awake again",
            Status.NotImplemented => "this machine cannot be suspended",
            Status.WouldBlock => "the machine is being suspended already",
            Status.AlreadyExists => "the machine is stopping already",
            Status.PeerDied => "this system has no Power subsystem",
            _ => "failed: status " + ((ulong)status).ToString(),
        };
    }
}
