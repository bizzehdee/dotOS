#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.ShellSubsystem
{
    /// <summary>The CPUs, and stopping and starting one (#101). Tested on the host.</summary>
    internal sealed class CpuCommand
    {
        private const int Looks = 200;                      // with the pause, longer than Init takes for the slowest CPU
        private readonly IPower? _power;
        private readonly Action<string> _writeLine;
        private readonly Action _pause;

        /// <param name="power">Null in a system without Power.</param>
        /// <param name="pause">Waits 50 ms.</param>
        public CpuCommand(IPower? power, Action<string> writeLine, Action pause)
        {
            _power = power;
            _writeLine = writeLine;
            _pause = pause;
        }

        /// <param name="words"><c>cpu</c>, or <c>cpu on|off number</c>.</param>
        public void Run(string[] words)
        {
            if (words.Length == 1)
                List();
            else if (words.Length == 3 && words[1] is "on" or "off" && uint.TryParse(words[2], out var cpu))
                Change(cpu, words[1] == "on");
            else
                _writeLine("cpu, or cpu on <number>, or cpu off <number>");
        }

        private void List()
        {
            for (uint cpu = 0; cpu < CpuRequestBits.MaxCpus; cpu++)
            {
                var status = Ask(cpu, CpuRequest.Look, out var isOnline);
                if (status == Status.NotFound && cpu != 0)
                    return;
                if (status != Status.Ok)
                {
                    _writeLine(Failure(cpu, status));
                    return;
                }

                _writeLine("cpu " + cpu.ToString() + (isOnline ? "  on" : "  off"));
            }
        }

        private void Change(uint cpu, bool isOn)
        {
            var status = Ask(cpu, isOn ? CpuRequest.BringBack : CpuRequest.TakeOffline, out _);
            _writeLine(status == Status.Ok ? "cpu " + cpu.ToString() + (isOn ? " is on" : " is off")
                : status == Status.AlreadyExists ? "cpu " + cpu.ToString() + (isOn ? " is on already" : " is off already")
                : Failure(cpu, status));
        }

        private Status Ask(uint cpu, CpuRequest request, out bool isOnline)
        {
            isOnline = false;
            if (_power == null)
                return Status.PeerDied;
            var status = _power.AskCpu(cpu, request);
            if (status != Status.Ok)
                return status;
            for (var i = 0; i < Looks; i++)
            {
                status = _power.CpuAnswer(out isOnline);
                if (status != Status.WouldBlock)
                    return status;
                _pause();
            }

            return Status.TimedOut;
        }

        private static string Failure(uint cpu, Status status) => status switch
        {
            Status.NotFound => "there is no cpu " + cpu.ToString(),
            Status.NotImplemented => "cpu " + cpu.ToString() + " has to stay on: the system started on it, or this machine cannot start a cpu again",
            Status.WouldBlock => "another cpu is changing; try again",
            Status.DeviceError => "cpu " + cpu.ToString() + " did not start",
            Status.PeerDied => "this system has no Power subsystem",
            _ => "failed: status " + ((ulong)status).ToString(),
        };
    }
}
