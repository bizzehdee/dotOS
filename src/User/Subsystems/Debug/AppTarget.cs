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
    /// is stopped; its faults sent to this subsystem's port. The protocol's thread calls everything here but
    /// <see cref="ReceiveFaults"/>, which has a thread of its own.
    /// </summary>
    /// <remarks>
    /// A fault is answered as soon as its thread is suspended, so that it stops on its way out and the port is free for the next one
    /// (#195): a thread can be stepped while another is stopped at a breakpoint. What came is kept as a <see cref="PendingStop"/> until the
    /// protocol asks for it. Trying the instruction again is right for each: a breakpoint that is gone by then is the program's own instruction.
    /// </remarks>
    internal sealed class AppTarget : IDebugTarget
    {
        private const ulong AnswerBit = 1;
        private const int MaxPasses = 100;
        private const ulong LongestStartNanoseconds = 10_000_000_000;      // to its first instruction
        private const int MaxBreakpoints = 128;

        private readonly ProcessServiceProxy _process;
        private readonly NativeApiProxy _apps;
        private readonly Endpoint _port;
        private readonly Notification _answer;
        private readonly Action _faulted;
        private readonly List<DebuggedThread> _stopped = new List<DebuggedThread>();
        private readonly List<Breakpoint> _breakpoints = new List<Breakpoint>();
        private readonly List<PendingStop> _pending = new List<PendingStop>();

        // Told and not resumed yet: what its thread is in, for passing it on, or over a breakpoint of the program's own.
        private readonly List<PendingStop> _told = new List<PendingStop>();
        private DebuggedProcess _app;
        private ulong _id;
        private bool _isStopped;
        private ResumePlan _plan;

        // Shared with the fault thread, under the lock.
        private Lock _lock;
        private bool _attached;
        private bool _held;
        private FaultKind _kind;
        private ulong _pc;
        private ulong _stackPointer;

        // For reading only, and there once the owner has said yes.
        private LogProxy _log;

        /// <summary><paramref name="port"/>: an endpoint to receive faults on; <paramref name="faulted"/> is called when one came.</summary>
        public AppTarget(ProcessServiceProxy process, NativeApiProxy apps, Endpoint port, Notification answer, Action faulted)
        {
            _process = process;
            _apps = apps;
            _port = port;
            _answer = answer;
            _faulted = faulted;
        }

        public Status Enable() => _process.EnableDebugging();

        public Status App(uint index, out ulong id, out string name) => _process.DebugApp(index, out id, out name);

        public Status Start(string name, string arguments, out ulong id)
        {
            id = 0;
            // ApiNative looks for the app first: without the owner's yes, not even whether there is one is for the line to know.
            return _process.DebugApp(0, out _, out _) == Status.MissingRights ? Status.MissingRights : _apps.StartForDebugging(name, arguments, out id);
        }

        public Status LogEvent(ulong index, out ulong number, out string component, out LogLevel level, out ulong time, out string message)
        {
            number = time = 0;
            component = message = string.Empty;
            level = LogLevel.Debug;
            if (_log == null)
            {
                var status = _process.DebugLog(out var reader);
                if (status != Status.Ok)
                    return status;
                _log = new LogProxy(reader);
            }

            return _log.Read(index, out number, out component, out level, out time, out message);
        }

        public Status Attach(ulong id, out ulong loadAddress)
        {
            var status = _process.DebugOpen(id, out var handle, out loadAddress, out var heldAt);
            if (status != Status.Ok)
                return status;
            var app = new DebuggedProcess(handle);
            SetAttached(true);
            status = app.SendFaultsTo(_port);
            if (status != Status.Ok)
            {
                SetAttached(false);
                // Nobody would ever let one go that is held.
                if (heldAt != 0)
                    app.Kill();
                app.Close();
                _process.DebugClose(id);
                return status;
            }

            _app = app;
            _id = id;
            if (heldAt == 0)
            {
                Stop();
                return Status.Ok;
            }

            if (StopAtEntry(heldAt))
                return Status.Ok;
            Kill();
            return Status.DeviceError;
        }

        // A thread that has never run has no registers to show. So it runs into a breakpoint at its first instruction, which is then taken out again.
        private bool StopAtEntry(ulong entry)
        {
            if (_app.PlaceBreakpoint(entry, out var before) != Status.Ok || _app.NextThread(0, out var thread) != Status.Ok)
                return false;
            var status = thread.Resume();
            thread.Close();
            var deadline = Clock.MonotonicNanoseconds + LongestStartNanoseconds;
            while (status == Status.Ok && _pending.Count == 0 && Clock.MonotonicNanoseconds < deadline && !_app.HasEnded(out _))
            {
                Thread.Sleep(1);
                TakeFault();
            }

            var isThere = _pending.Count == 1 && _pending[0].ProgramCounter == entry;
            _pending.Clear();
            _app.RemoveBreakpoint(entry, before);
            return isThere;
        }

        public bool Kill()
        {
            if (_app == null || _app.Kill() != Status.Ok)
                return false;
            LetGo();
            return true;
        }

        public void Detach()
        {
            if (_app == null)
                return;
            Stop();
            TakeFault();
            RemoveBreakpoints();
            _app.StopSendingFaults();
            SetAttached(false);
            ResumeThreads(null);
            Close();
        }

        /// <summary>Whether the attached app has ended, after which it is let go of.</summary>
        public bool HasEnded(out ulong code)
        {
            code = 0;
            if (_app == null || !_app.HasEnded(out code))
                return false;
            LetGo();
            return true;
        }

        // Of one that has ended or is about to.
        private void LetGo()
        {
            SetAttached(false);
            for (var i = 0; i < _stopped.Count; i++)
                _stopped[i].Close();
            _stopped.Clear();
            _isStopped = false;
            Close();
        }

        public void Stop()
        {
            if (_app == null)
                return;
            StopThreads();
            _plan = null;

            // A step that was under way is over; its breakpoints are nobody's.
            var none = FaultKind.Other;
            _app.EndStep(ref none, 0);
        }

        private void StopThreads()
        {
            if (_isStopped)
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

        public void Resume(ResumePlan plan)
        {
            if (_app == null)
                return;
            _plan = plan;
            if (FindStop() >= 0)
                return;
            for (var i = 0; i < _told.Count; i++)
            {
                // It faults once more, and nobody hears of it. Nor would anybody hear of a breakpoint after that.
                if (_told[i].Thread != plan.Deliver || !Runs(plan.Deliver))
                    continue;
                RemoveBreakpoints();
                _app.StopSendingFaults();
            }

            for (var i = _told.Count - 1; i >= 0; i--)
            {
                if (!Runs(_told[i].Thread))
                    continue;
                if (_told[i].Thread != plan.Deliver && _told[i].Kind == FaultKind.Breakpoint)
                    PassOver(_told[i]);
                _told.RemoveAt(i);
            }

            Run();
        }

        public bool TakeStop(out ulong thread, out int signal, out bool isBreakpoint)
        {
            thread = 0;
            signal = 0;
            isBreakpoint = false;
            if (_app == null)
                return false;
            var ran = !_isStopped;
            TakeFault();
            var index = _plan == null ? -1 : FindStop();
            if (index < 0)
            {
                // What came was nothing to tell, such as the end of a step that another thread's stop had cut short.
                if (ran && _isStopped)
                    Run();
                return false;
            }

            var stop = _pending[index];
            _pending.RemoveAt(index);
            _told.Add(stop);
            _plan = null;
            thread = stop.Thread;
            isBreakpoint = stop.Kind == FaultKind.Breakpoint && FindBreakpoint(stop.ProgramCounter) >= 0;
            signal = stop.Kind == FaultKind.Instruction ? GdbServer.SignalIllegal
                : stop.Kind == FaultKind.Breakpoint || stop.Kind == FaultKind.Step ? GdbServer.SignalTrap
                : GdbServer.SignalSegment;
            return true;
        }

        public ulong[] Threads()
        {
            var numbers = new ulong[_stopped.Count];
            for (var i = 0; i < numbers.Length; i++)
                numbers[i] = _stopped[i].Number;
            return numbers;
        }

        public ulong[] Registers(ulong thread) => Find(thread)?.Registers();

        public bool SetRegisters(ulong thread, ulong[] words)
        {
            var found = Find(thread);
            return found != null && found.SetRegisters(words) == Status.Ok;
        }

        public bool Read(ulong address, Span<byte> destination)
        {
            if (_app == null || _app.Read(address, destination) != Status.Ok)
                return false;
            for (var i = 0; i < _breakpoints.Count; i++)
            {
                for (var j = 0; j < DebuggedProcess.BreakpointBytes; j++)
                {
                    var at = _breakpoints[i].Address + (ulong)j - address;
                    if (at < (ulong)destination.Length)
                        destination[(int)at] = (byte)(_breakpoints[i].Before >> (8 * j));
                }
            }

            return true;
        }

        public bool Write(ulong address, ReadOnlySpan<byte> bytes)
        {
            if (_app == null)
                return false;
            var written = bytes.ToArray();
            for (var i = 0; i < _breakpoints.Count; i++)
            {
                for (var j = 0; j < DebuggedProcess.BreakpointBytes; j++)
                {
                    var at = _breakpoints[i].Address + (ulong)j - address;
                    if (at >= (ulong)bytes.Length)
                        continue;
                    _breakpoints[i].Before = _breakpoints[i].Before & ~(0xFFu << (8 * j)) | (uint)bytes[(int)at] << (8 * j);
                    written[(int)at] = (byte)(DebuggedProcess.BreakpointInstruction >> (8 * j));
                }
            }

            return _app.Write(address, written) == Status.Ok;
        }

        public bool SetBreakpoint(ulong address)
        {
            if (_app == null)
                return false;
            if (FindBreakpoint(address) >= 0)
                return true;
            if (_breakpoints.Count == MaxBreakpoints || _app.PlaceBreakpoint(address, out var before) != Status.Ok)
                return false;
            _breakpoints.Add(new Breakpoint { Address = address, Before = before });
            return true;
        }

        public void ClearBreakpoint(ulong address)
        {
            var index = FindBreakpoint(address);
            if (index >= 0)
                RemoveBreakpoint(index);
        }

        /// <summary>The fault thread: hands over each fault, and answers it once its thread is suspended. Returns when the port is gone, as Init ends the subsystem.</summary>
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
                    _kind = kind;
                    _pc = pc;
                    _stackPointer = stackPointer;
                }

                _lock.Exit();
                if (hold)
                {
                    _faulted();
                    while (_answer.Wait(out var bits) == Status.Ok && (bits & AnswerBit) == 0)
                    {
                    }
                }

                FaultPort.Answer(end: false);
            }
        }

        // Takes in what the fault thread holds, if anything: stops the app, and finds which thread it was by its pc and stack pointer, which
        // the message carries and no two threads share.
        private void TakeFault()
        {
            _lock.Enter();
            var held = _held;
            var kind = _kind;
            var pc = _pc;
            var stackPointer = _stackPointer;
            _lock.Exit();
            if (!held)
                return;
            StopThreads();
            _app.EndStep(ref kind, pc);
            for (var i = 0; i < _stopped.Count; i++)
            {
                var words = _stopped[i].Registers();
                if (words != null && words[DebuggedThread.ProgramCounter] == pc && words[DebuggedThread.StackPointer] == stackPointer)
                {
                    _pending.Add(new PendingStop { Thread = _stopped[i].Number, Kind = kind, ProgramCounter = pc });
                    break;
                }
            }

            LetGoOfFault();
        }

        private void LetGoOfFault()
        {
            _lock.Enter();
            var held = _held;
            _held = false;
            _lock.Exit();
            if (held)
                _answer.Signal(AnswerBit);
        }

        // The first thing to tell of a thread that the plan lets run, or -1. What is no longer true is forgotten.
        private int FindStop()
        {
            for (var i = 0; i < _pending.Count; i++)
            {
                var stop = _pending[i];
                if (!Runs(stop.Thread))
                    continue;
                var isReal = Find(stop.Thread) != null && stop.Kind switch
                {
                    FaultKind.Step => stop.Thread == _plan.Step,
                    FaultKind.Breakpoint => _app.BreakpointAt(stop.ProgramCounter) != 0,
                    _ => true,
                };
                if (isReal)
                    return i;
                _pending.RemoveAt(i--);
            }

            return -1;
        }

        private bool Runs(ulong thread)
        {
            if (_plan.Threads == null)
                return true;
            for (var i = 0; i < _plan.Threads.Length; i++)
            {
                if (_plan.Threads[i] == thread)
                    return true;
            }

            return false;
        }

        // One that the program has in its own code: tried again, it would stop there for ever. Not when GDB has moved the thread away.
        private void PassOver(PendingStop stop)
        {
            if (FindBreakpoint(stop.ProgramCounter) >= 0)
                return;
            var length = _app.BreakpointAt(stop.ProgramCounter);
            var words = Registers(stop.Thread);
            if (length == 0 || words == null || words[DebuggedThread.ProgramCounter] != stop.ProgramCounter)
                return;
            words[DebuggedThread.ProgramCounter] += (ulong)length;
            SetRegisters(stop.Thread, words);
        }

        // Lets the plan's threads go, or only the one that steps while there are breakpoints for its step in the code.
        private void Run()
        {
            var step = _plan.Step == 0 ? null : Find(_plan.Step);
            if (step != null && _app.PrepareStep(step) == Status.Ok && _app.StepsAlone)
                ResumeThreads(new[] { _plan.Step });
            else
                ResumeThreads(_plan.Threads);
        }

        // null: all of them.
        private void ResumeThreads(ulong[] threads)
        {
            for (var i = _stopped.Count - 1; i >= 0; i--)
            {
                var runs = threads == null;
                for (var j = 0; !runs && j < threads.Length; j++)
                    runs = threads[j] == _stopped[i].Number;
                if (!runs)
                    continue;
                _stopped[i].Resume();
                _stopped[i].Close();
                _stopped.RemoveAt(i);
            }

            _isStopped = false;
        }

        private void SetAttached(bool attached)
        {
            _lock.Enter();
            _attached = attached;
            _lock.Exit();
        }

        // Its capability goes, and Process stops counting it as debugged. A fault thread still holding one is let go.
        private void Close()
        {
            LetGoOfFault();
            _breakpoints.Clear();
            _pending.Clear();
            _told.Clear();
            _plan = null;
            _app.Close();
            _app = null;
            _process.DebugClose(_id);
        }

        private int FindBreakpoint(ulong address)
        {
            for (var i = 0; i < _breakpoints.Count; i++)
            {
                if (_breakpoints[i].Address == address)
                    return i;
            }

            return -1;
        }

        private void RemoveBreakpoints()
        {
            while (_breakpoints.Count != 0)
                RemoveBreakpoint(_breakpoints.Count - 1);
        }

        private void RemoveBreakpoint(int index)
        {
            _app.RemoveBreakpoint(_breakpoints[index].Address, _breakpoints[index].Before);
            _breakpoints.RemoveAt(index);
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

        private sealed class Breakpoint
        {
            public ulong Address;
            public uint Before;
        }

        private sealed class PendingStop
        {
            public ulong Thread;
            public FaultKind Kind;
            public ulong ProgramCounter;
        }
    }
}
