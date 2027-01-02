using System;
using DotOS.Abi;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Processes
{
    /// <summary>
    /// Another process through a capability with Manage (#61), as the Debug subsystem uses one: its threads, its memory, and
    /// where its faults go. The capability is the whole authority: there is no way here to get one.
    /// </summary>
    public sealed unsafe class DebuggedProcess
    {
        private const int MaxStepStops = StepTargets.Most;

        private readonly ulong _process;

        // The temporary breakpoints of a step, and what was there (#194).
        private readonly ulong[] _stepStops = new ulong[MaxStepStops];
        private readonly uint[] _stepCode = new uint[MaxStepStops];
        private int _stepStopCount;

        /// <summary>
        /// Whether <see cref="PrepareStep"/> put breakpoints into the code, which the other threads must not run into, and the instruction
        /// does not wait for any of them, as a system call may.
        /// </summary>
        public bool StepsAlone { get; private set; }

        /// <summary>Owns <paramref name="process"/> from then on.</summary>
        public DebuggedProcess(Capability process) => _process = process.Handle;

        /// <summary>
        /// The running thread with the lowest number above <paramref name="after"/>; <see cref="Status.NotFound"/> past the
        /// last. The caller closes it.
        /// </summary>
        public Status NextThread(ulong after, out DebuggedThread thread)
        {
            ProcessThreadInfo info;
            var status = Syscalls.ProcessThread(_process, after, &info);
            thread = status == Status.Ok ? new DebuggedThread(info.Handle, info.Number) : null;
            return status;
        }

        /// <summary>Copies the process's memory at <paramref name="address"/>; not Ok when any of it is not mapped.</summary>
        public Status Read(ulong address, Span<byte> destination)
        {
            if (destination.Length == 0)
                return Status.Ok;
            fixed (byte* start = &destination[0])
            {
                for (var done = 0; done < destination.Length; done += (int)DebugLimits.MaxReadBytes)
                {
                    var left = (ulong)(destination.Length - done);
                    var status = Syscalls.ProcessRead(_process, address + (ulong)done, start + done, left < DebugLimits.MaxReadBytes ? left : DebugLimits.MaxReadBytes);
                    if (status != Status.Ok)
                        return status;
                }
            }

            return Status.Ok;
        }

        /// <summary>
        /// Changes the process's memory at <paramref name="address"/> (#193), its code included; not Ok when any of it is not mapped,
        /// after changing what came before. Suspend its threads first, unless it is one aligned instruction that is changed.
        /// </summary>
        public Status Write(ulong address, ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length == 0)
                return Status.Ok;
            fixed (byte* start = &bytes[0])
            {
                for (var done = 0; done < bytes.Length; done += (int)DebugLimits.MaxWriteBytes)
                {
                    var left = (ulong)(bytes.Length - done);
                    var status = Syscalls.ProcessWrite(_process, address + (ulong)done, start + done, left < DebugLimits.MaxWriteBytes ? left : DebugLimits.MaxWriteBytes);
                    if (status != Status.Ok)
                        return status;
                }
            }

            return Status.Ok;
        }

        /// <summary>
        /// Has a thread that is suspended or held in a fault run one instruction once it goes on (#194), or one load-exclusive and
        /// store-exclusive loop, which would never end if anything came between. A fault follows, of kind <see cref="FaultKind.Step"/>
        /// unless the instruction faults itself; then comes <see cref="EndStep"/>. The process's other threads have to stay stopped
        /// until then: where the CPU cannot step, breakpoints are in the code meanwhile.
        /// </summary>
        public Status PrepareStep(DebuggedThread thread)
        {
            var registers = thread.Registers();
            if (registers == null)
                return Status.WouldBlock;
            StepsAlone = false;
            var at = registers[DebuggedThread.ProgramCounter];
            var targets = new StepTargets();
            if (ImageTls.Machine != ImageTls.MachineX64)
            {
                // Less where the code ends soon. With none at all, the thread faults where it is.
                Span<byte> code = stackalloc byte[StepTargets.CodeBytes];
                var length = code.Length;
                while (length != 0 && Read(at, code.Slice(0, length)) != Status.Ok)
                    length = length > sizeof(uint) ? length - sizeof(uint) : length / 2 & ~1;
                if (ImageTls.Machine == ImageTls.MachineArm64)
                    targets.FindArm64(code.Slice(0, length), at);
                else
                    targets.FindRiscV(code.Slice(0, length), at, registers);
                if (length == 0)
                    return Status.Ok;
                StepsAlone = targets.Count != 0 && !StepTargets.IsRiscVSystemCall(code.Slice(0, length));
            }

            if (targets.Count == 0)
                return thread.Step();
            for (var i = 0; i < targets.Count; i++)
            {
                var status = PlaceStepStop(targets[i]);
                if (status != Status.Ok)
                {
                    RemoveStepStops();
                    return status;
                }
            }

            return Status.Ok;
        }

        /// <summary>
        /// After the fault that ended a step, before any thread goes on: takes its breakpoints out of the code. One of these was no
        /// breakpoint of the program's: <paramref name="kind"/> becomes <see cref="FaultKind.Step"/>.
        /// </summary>
        public void EndStep(ref FaultKind kind, ulong pc)
        {
            for (var i = 0; i < _stepStopCount && kind == FaultKind.Breakpoint; i++)
            {
                if (_stepStops[i] == pc)
                    kind = FaultKind.Step;
            }

            RemoveStepStops();
        }

        private Status PlaceStepStop(ulong address)
        {
            var status = PlaceBreakpoint(address, out var before);
            if (status != Status.Ok)
                return status == Status.InvalidAddress ? Status.Ok : status;        // the thread faults there by itself
            _stepStops[_stepStopCount] = address;
            _stepCode[_stepStopCount++] = before;
            return Status.Ok;
        }

        private void RemoveStepStops()
        {
            while (_stepStopCount != 0)
            {
                _stepStopCount--;
                RemoveBreakpoint(_stepStops[_stepStopCount], _stepCode[_stepStopCount]);
            }
        }

        /// <summary>The bytes that <see cref="PlaceBreakpoint"/> changes: int3, brk #0, or c.ebreak, which fits wherever a riscv64 instruction can be.</summary>
        public static int BreakpointBytes => ImageTls.Machine == ImageTls.MachineX64 ? 1 : ImageTls.Machine == ImageTls.MachineArm64 ? 4 : 2;

        /// <summary>The instruction itself, in its lowest <see cref="BreakpointBytes"/>.</summary>
        public static uint BreakpointInstruction => ImageTls.Machine == ImageTls.MachineX64 ? 0xCCu : ImageTls.Machine == ImageTls.MachineArm64 ? 0xD420_0000u : 0x9002u;

        /// <summary>Puts a breakpoint where an instruction begins (#195). <paramref name="before"/>, what was there, is for <see cref="RemoveBreakpoint"/>.</summary>
        public Status PlaceBreakpoint(ulong address, out uint before)
        {
            before = 0;
            Span<byte> bytes = stackalloc byte[sizeof(uint)];
            var code = bytes.Slice(0, BreakpointBytes);
            var status = Read(address, code);
            if (status != Status.Ok)
                return status;
            for (var i = 0; i < code.Length; i++)
                before |= (uint)code[i] << (8 * i);
            return WriteCode(address, BreakpointInstruction);
        }

        public Status RemoveBreakpoint(ulong address, uint before) => WriteCode(address, before);

        /// <summary>How long the breakpoint instruction at <paramref name="address"/> is, of any kind the architecture has; 0 for anything else.</summary>
        public int BreakpointAt(ulong address)
        {
            Span<byte> bytes = stackalloc byte[sizeof(uint)];
            var code = bytes.Slice(0, BreakpointBytes);
            if (Read(address, code) != Status.Ok)
                return 0;
            if (ImageTls.Machine == ImageTls.MachineX64)
                return code[0] == 0xCC ? 1 : 0;
            if (ImageTls.Machine == ImageTls.MachineArm64)
                return (code[0] & 0x1F) == 0 && (code[2] & 0xE0) == 0x20 && code[3] == 0xD4 ? 4 : 0;         // brk with any number
            if (code[0] == 0x02 && code[1] == 0x90)
                return 2;
            return Read(address, bytes) == Status.Ok && bytes[0] == 0x73 && bytes[1] == 0 && bytes[2] == 0x10 && bytes[3] == 0 ? 4 : 0;
        }

        private Status WriteCode(ulong address, uint instruction)
        {
            Span<byte> code = stackalloc byte[sizeof(uint)];
            for (var i = 0; i < code.Length; i++)
                code[i] = (byte)(instruction >> (8 * i));
            return Write(address, code.Slice(0, BreakpointBytes));
        }

        /// <summary>Its faults go to <paramref name="port"/> from now on (<see cref="FaultPort"/>), in place of any port it had.</summary>
        public Status SendFaultsTo(Endpoint port) => Syscalls.ExceptionPortBind(_process, port.Handle);

        /// <summary>Its faults end it again.</summary>
        public Status StopSendingFaults() => Syscalls.ExceptionPortBind(_process, 0);

        /// <summary>Whether it has ended, and then with which code; a kill's or a fault's is <see cref="ChildProcess.KilledExitCode"/>.</summary>
        public bool HasEnded(out ulong code) => Syscalls.ProcessExitStatus(_process, out code) != Status.WouldBlock;

        /// <summary>Ends it, as a fault would (#204).</summary>
        public Status Kill() => Syscalls.ProcessKill(_process);

        public void Close() => Syscalls.CapClose(_process);
    }

    /// <summary>A thread of a <see cref="DebuggedProcess"/> (#61).</summary>
    public sealed unsafe class DebuggedThread
    {
        /// <summary>The words <see cref="Registers"/> gives: 32 general registers in the architecture's numbering, pc, sp, flags, TLS.</summary>
        public const int RegisterWords = ThreadRegisters.Words;

        public const int ProgramCounter = ThreadRegisters.GeneralCount;
        public const int StackPointer = ThreadRegisters.GeneralCount + 1;

        private const int StateLooks = 100;

        private readonly ulong _thread;

        internal DebuggedThread(ulong thread, ulong number)
        {
            _thread = thread;
            Number = number;
        }

        /// <summary>Its number in its process, never used again there.</summary>
        public ulong Number { get; }

        /// <summary>Stops it before it next runs its own code. Counted: each needs its own <see cref="Resume"/>.</summary>
        public Status Suspend() => Syscalls.ThreadSuspend(_thread);

        public Status Resume() => Syscalls.ThreadResume(_thread);

        internal Status Step() => Syscalls.ThreadStep(_thread);

        /// <summary>
        /// Its registers while suspended or held in a fault; null otherwise, and for a thread suspended before it first ran,
        /// which has none yet. A suspended thread whose wait has just ended is unreadable until it stops, so this looks again.
        /// </summary>
        public ulong[] Registers()
        {
            ThreadRegisters registers;
            var status = Syscalls.ThreadGetState(_thread, &registers);
            for (var i = 0; i < StateLooks && status == Status.WouldBlock; i++)
            {
                Thread.Sleep(1);
                status = Syscalls.ThreadGetState(_thread, &registers);
            }

            if (status != Status.Ok)
                return null;
            var words = new ulong[RegisterWords];
            for (var i = 0; i < RegisterWords; i++)
                words[i] = ((ulong*)&registers)[i];
            return words;
        }

        /// <summary>
        /// Gives it the registers that <see cref="Registers"/> would read (#195), while it is suspended or held in a fault; not while it is
        /// blocked in a system call, which has yet to write its results.
        /// </summary>
        public Status SetRegisters(ulong[] words)
        {
            ThreadRegisters registers;
            for (var i = 0; i < RegisterWords; i++)
                ((ulong*)&registers)[i] = words[i];
            var status = Syscalls.ThreadSetState(_thread, &registers);
            for (var i = 0; i < StateLooks && status == Status.WouldBlock; i++)
            {
                Thread.Sleep(1);
                status = Syscalls.ThreadSetState(_thread, &registers);
            }

            return status;
        }

        public void Close() => Syscalls.CapClose(_thread);
    }

    /// <summary>A fault a process sent to its port (#61).</summary>
    public enum FaultKind
    {
        Memory = (int)ExceptionKind.MemoryFault,
        Instruction = (int)ExceptionKind.InvalidInstruction,
        Breakpoint = (int)ExceptionKind.Breakpoint,
        Other = (int)ExceptionKind.Other,

        /// <summary>No fault: a step has ended (#194).</summary>
        Step = (int)ExceptionKind.Step,
    }

    /// <summary>
    /// Receives faults (#61, over #41's exception ports). The thread that received one holds the faulting thread until the
    /// same thread answers it.
    /// </summary>
    public static unsafe class FaultPort
    {
        /// <summary>Waits for a fault on <paramref name="port"/>, from its pc and stack pointer on; any other message is refused.</summary>
        public static Status Receive(Endpoint port, out FaultKind kind, out ulong pc, out ulong stackPointer, out ulong address)
        {
            kind = FaultKind.Other;
            pc = stackPointer = address = 0;
            var buffer = IpcBuffers.Current();
            if (buffer == null)
                return Status.QuotaExceeded;
            while (true)
            {
                IpcRegisters registers = default;
                var status = Syscalls.Ipc(SyscallNumber.Recv, port.Handle, ref registers);
                if (status != Status.Ok)
                    return status;
                if (MessageInfo.Label(registers.Info) == ExceptionMessage.Label && MessageInfo.Words(registers.Info) == ExceptionMessage.Words)
                {
                    kind = (FaultKind)registers.Word0;
                    pc = registers.Word1;
                    address = registers.Word2;
                    stackPointer = buffer->Words[DebuggedThread.StackPointer];
                    return Status.Ok;
                }

                for (var i = 0; i < MessageInfo.Capabilities(registers.Info); i++)
                    Syscalls.CapClose(buffer->Capabilities[i]);
                registers = default;
                registers.Info = MessageInfo.Make((ulong)Status.NotImplemented, 0, 0);
                Syscalls.Ipc(SyscallNumber.Reply, 0, ref registers);
            }
        }

        /// <summary>Lets the thread try the instruction again, or (<paramref name="end"/>) ends its process as without a port.</summary>
        public static Status Answer(bool end) => Syscalls.ExceptionReply(end ? ExceptionMessage.Kill : ExceptionMessage.Resume, null);
    }
}
