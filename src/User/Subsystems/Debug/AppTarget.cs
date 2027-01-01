using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.DebugSubsystem
{
    /// <summary>
    /// The app being debugged (#61): opened through Process, which decides whether it may be; every thread suspended while it
    /// is stopped; its faults sent to this subsystem's port, where one is held until the app goes on. The protocol's thread
    /// calls everything here but <see cref="ReceiveFaults"/>, which has a thread of its own.
    /// </summary>
    internal sealed class AppTarget : IDebugTarget
    {
        private const ulong AnswerBit = 1;
        private const int MaxPasses = 100;

        private readonly ProcessServiceProxy _process;
        private readonly Endpoint _port;
        private readonly Notification _answer;
        private readonly Action _faulted;
        private readonly List<DebuggedThread> _stopped = new List<DebuggedThread>();
        private DebuggedProcess _app;
        private ulong _id;
        private bool _isStopped;

        // Shared with the fault thread, under the lock.
        private Lock _lock;
        private bool _attached;
        private bool _held;
        private bool _reported;
        private bool _end;
        private FaultKind _kind;
        private ulong _pc;
        private ulong _stackPointer;

        /// <summary><paramref name="port"/>: an endpoint to receive faults on; <paramref name="faulted"/> is called when one came.</summary>
        public AppTarget(ProcessServiceProxy process, Endpoint port, Notification answer, Action faulted)
        {
            _process = process;
            _port = port;
            _answer = answer;
            _faulted = faulted;
        }

        public Status Enable() => _process.EnableDebugging();

        public Status App(uint index, out ulong id, out string name) => _process.DebugApp(index, out id, out name);

        public Status Attach(ulong id, out ulong loadAddress)
        {
            var status = _process.DebugOpen(id, out var handle, out loadAddress);
            if (status != Status.Ok)
                return status;
            var app = new DebuggedProcess(handle);
            _lock.Enter();
            _attached = true;
            _lock.Exit();
            status = app.SendFaultsTo(_port);
            if (status != Status.Ok)
            {
                _lock.Enter();
                _attached = false;
                _lock.Exit();
                app.Close();
                _process.DebugClose(id);
                return status;
            }

            _app = app;
            _id = id;
            Stop();
            return Status.Ok;
        }

        public void Detach()
        {
            if (_app == null)
                return;
            _app.StopSendingFaults();
            _lock.Enter();
            _attached = false;
            _lock.Exit();
            Continue(false);            // a fault it is held in is tried again, and now ends it
            Close();
        }

        /// <summary>Whether the attached app has ended, after which it is let go of.</summary>
        public bool HasEnded(out ulong code)
        {
            code = 0;
            if (_app == null || !_app.HasEnded(out code))
                return false;
            _lock.Enter();
            _attached = false;
            _lock.Exit();
            CloseThreads(resume: false);
            Close();
            return true;
        }

        public void Stop()
        {
            if (_app == null || _isStopped)
                return;
            // Again until a pass finds no new thread: one still running may have started another behind the walk.
            var found = true;
            for (var pass = 0; found && pass < MaxPasses; pass++)
            {
                found = false;
                ulong after = 0;
                while (_app.NextThread(after, out var thread) == Status.Ok)
                {
                    after = thread.Number;
                    if (Find(thread.Number) != null || thread.Suspend() != Status.Ok)
                    {
                        thread.Close();
                        continue;
                    }

                    Insert(thread);
                    found = true;
                }
            }

            _isStopped = true;
        }

        public void Continue(bool deliverFault)
        {
            CloseThreads(resume: true);
            _lock.Enter();
            var held = _held;
            _held = false;
            _end = deliverFault;
            _lock.Exit();
            if (held)
                _answer.Signal(AnswerBit);
        }

        public ulong[] Threads()
        {
            var numbers = new ulong[_stopped.Count];
            for (var i = 0; i < numbers.Length; i++)
                numbers[i] = _stopped[i].Number;
            return numbers;
        }

        public ulong[] Registers(ulong thread) => Find(thread)?.Registers();

        public bool Read(ulong address, Span<byte> destination) => _app != null && _app.Read(address, destination) == Status.Ok;

        /// <summary>
        /// The fault the app is held in, once: stops the app, and finds which thread it was by its pc and stack pointer, which
        /// the message carries and no two threads share.
        /// </summary>
        public bool TakeFault(out ulong thread, out int signal)
        {
            thread = 0;
            signal = 0;
            _lock.Enter();
            var fresh = _held && !_reported;
            _reported |= fresh;
            var kind = _kind;
            var pc = _pc;
            var stackPointer = _stackPointer;
            _lock.Exit();
            if (!fresh || _app == null)
                return false;
            Stop();
            for (var i = 0; i < _stopped.Count; i++)
            {
                var words = _stopped[i].Registers();
                if (words != null && words[DebuggedThread.ProgramCounter] == pc && words[DebuggedThread.StackPointer] == stackPointer)
                    thread = _stopped[i].Number;
            }

            signal = kind == FaultKind.Instruction ? GdbServer.SignalIllegal : kind == FaultKind.Breakpoint ? GdbServer.SignalTrap : GdbServer.SignalSegment;
            return true;
        }

        /// <summary>The fault thread: holds each fault until the app goes on. Returns when the port is gone, as Init ends the subsystem.</summary>
        public Status ReceiveFaults()
        {
            while (true)
            {
                var status = FaultPort.Receive(_port, out var kind, out var pc, out var stackPointer, out _);
                if (status != Status.Ok)
                    return status;
                _lock.Enter();
                var hold = _attached;
                if (hold)
                {
                    _held = true;
                    _reported = false;
                    _kind = kind;
                    _pc = pc;
                    _stackPointer = stackPointer;
                }

                _lock.Exit();
                var end = false;
                if (hold)
                {
                    _faulted();
                    while (_answer.Wait(out var bits) == Status.Ok && (bits & AnswerBit) == 0)
                    {
                    }

                    _lock.Enter();
                    end = _end;
                    _lock.Exit();
                }

                FaultPort.Answer(end);
            }
        }

        private void CloseThreads(bool resume)
        {
            for (var i = 0; i < _stopped.Count; i++)
            {
                if (resume)
                    _stopped[i].Resume();
                _stopped[i].Close();
            }

            _stopped.Clear();
            _isStopped = false;
        }

        // Its capability goes, and Process stops counting it as debugged. A fault thread still holding one is let go.
        private void Close()
        {
            _lock.Enter();
            var held = _held;
            _held = false;
            _end = false;
            _lock.Exit();
            if (held)
                _answer.Signal(AnswerBit);
            _app.Close();
            _app = null;
            _process.DebugClose(_id);
        }

        private DebuggedThread Find(ulong number)
        {
            for (var i = 0; i < _stopped.Count; i++)
            {
                if (_stopped[i].Number == number)
                    return _stopped[i];
            }

            return null;
        }

        // Lowest number first.
        private void Insert(DebuggedThread thread)
        {
            var at = _stopped.Count;
            _stopped.Add(thread);
            while (at > 0 && _stopped[at - 1].Number > thread.Number)
            {
                _stopped[at] = _stopped[at - 1];
                at--;
            }

            _stopped[at] = thread;
        }
    }
}
