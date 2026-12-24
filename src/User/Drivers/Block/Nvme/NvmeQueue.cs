#nullable enable
using System.Threading;
using DotKernel.Abi;

namespace DotKernel.Drivers.Block.Nvme
{
    /// <summary>A command's fields that this driver uses (NVMe 1.4 §4.2); the rest are 0.</summary>
    internal struct NvmeCommand
    {
        public byte Opcode;
        public uint Namespace;

        /// <summary>Its data's address: whole pages, physically contiguous.</summary>
        public ulong Data;

        /// <summary>The second page's address, or that of the list of the pages after the first.</summary>
        public ulong MoreData;
        public uint Dword10;
        public uint Dword11;
        public uint Dword12;
    }

    /// <summary>
    /// A submission queue and its completion queue (#70; NVMe 1.4 §4.1), one command at a time. The controller is not trusted: a
    /// completion for anything but the command that was given marks the queue <see cref="IsBroken"/>. Beside it there can be one that
    /// the controller keeps until it has an event to report (#72).
    /// </summary>
    internal sealed class NvmeQueue
    {
        private const int CommandBytes = 64;
        private const int CompletionBytes = 16;
        private const uint PhaseBit = 1 << 16;
        private const int StatusShift = 17;
        private const ushort EventCommand = ushort.MaxValue;    // no other command gets this identifier

        private readonly DmaBuffer _submissions;
        private readonly DmaBuffer _completions;
        private readonly RegisterBlock _registers;
        private readonly ulong _submissionDoorbell;
        private readonly ulong _completionDoorbell;
        private int _tail;
        private int _head;
        private uint _phase;
        private ushort _command;
        private bool _isListening;

        public NvmeQueue(DmaBuffer submissions, DmaBuffer completions, RegisterBlock registers, ulong submissionDoorbell, ulong completionDoorbell, int size)
        {
            _submissions = submissions;
            _completions = completions;
            _registers = registers;
            _submissionDoorbell = submissionDoorbell;
            _completionDoorbell = completionDoorbell;
            Size = size;
            Reset();
        }

        public static int SubmissionBytes(int size) => size * CommandBytes;

        public static int CompletionQueueBytes(int size) => size * CompletionBytes;

        public int Size { get; }

        public ulong SubmissionAddress => _submissions.PhysicalAddress;

        public ulong CompletionAddress => _completions.PhysicalAddress;

        public bool IsBroken { get; private set; }

        /// <summary>The last command's status, type and code together: 0 for success (§4.6.1).</summary>
        public uint Failure { get; private set; }

        /// <summary>Whether the controller has an event command, and has not completed it yet.</summary>
        public bool IsListening => _isListening;

        /// <summary>What the last event command was completed with: dword 0, and its status.</summary>
        public uint Event { get; private set; }

        public uint EventFailure { get; private set; }

        /// <summary>Empty, as the controller expects a new queue. Only while the controller does not use it.</summary>
        public void Reset()
        {
            _submissions.Span.Clear();
            _completions.Span.Clear();
            _submissions.SyncForDevice();
            _completions.SyncForDevice();
            _tail = _head = 0;
            _phase = PhaseBit;
            IsBroken = false;
            _isListening = false;
        }

        public void Submit(in NvmeCommand command)
        {
            _command = (ushort)((_command + 1) % EventCommand);
            Submit(command, _command);
        }

        /// <summary>Gives the controller a command that it completes when something happens. Only while it has none.</summary>
        public void Listen(in NvmeCommand command)
        {
            _isListening = true;
            Submit(command, EventCommand);
        }

        private void Submit(in NvmeCommand command, ushort number)
        {
            var at = _tail * CommandBytes;
            _submissions.Write32(at, command.Opcode | (uint)number << 16);
            _submissions.Write32(at + 4, command.Namespace);
            for (var i = 8; i < 24; i += 8)
                _submissions.Write64(at + i, 0);
            _submissions.Write64(at + 24, command.Data);
            _submissions.Write64(at + 32, command.MoreData);
            _submissions.Write32(at + 40, command.Dword10);
            _submissions.Write32(at + 44, command.Dword11);
            _submissions.Write32(at + 48, command.Dword12);
            for (var i = 52; i < CommandBytes; i += 4)
                _submissions.Write32(at + i, 0);
            _submissions.SyncForDevice(at, CommandBytes);
            _tail = (_tail + 1) % Size;
            Interlocked.MemoryBarrier();            // the command before the doorbell
            _registers.Write32(_submissionDoorbell, (uint)_tail);
        }

        /// <summary>Whether the command has ended, successfully or not, or the queue is broken.</summary>
        public bool TryComplete()
        {
            while (!IsBroken)
            {
                if (!TryTake(out var number, out var result, out var failure))
                    return false;
                if (_isListening && number == EventCommand)
                {
                    EndListening(result, failure);
                    continue;
                }

                Failure = failure;
                IsBroken = number != _command;
                return true;
            }

            return true;
        }

        /// <summary>While no other command is given: takes the event, if there is one.</summary>
        public void CollectEvent()
        {
            if (!_isListening || IsBroken || !TryTake(out var number, out var result, out var failure))
                return;
            if (number == EventCommand)
                EndListening(result, failure);
            else
                IsBroken = true;
        }

        private void EndListening(uint result, uint failure)
        {
            _isListening = false;
            Event = result;
            EventFailure = failure;
        }

        private bool TryTake(out ushort number, out uint result, out uint failure)
        {
            number = 0;
            result = failure = 0;
            var at = _head * CompletionBytes;
            _completions.SyncForCpu(at, CompletionBytes);
            var last = _completions.Read32(at + 12);
            if ((last & PhaseBit) != _phase)
                return false;
            Interlocked.MemoryBarrier();            // the phase before the rest of the entry
            number = (ushort)last;
            failure = last >> StatusShift & 0x7FF;  // without the More and Do Not Retry bits
            result = _completions.Read32(at);
            _head++;
            if (_head == Size)
            {
                _head = 0;
                _phase ^= PhaseBit;
            }

            _registers.Write32(_completionDoorbell, (uint)_head);
            return true;
        }
    }
}
