#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.EmbeddedControl
{
    /// <summary>
    /// The Embedded Controller's protocol (#64; ACPI 6.x, "Embedded Controller Interface"): 256 bytes behind a command/status and a
    /// data register, and a queue of events. One command runs at a time: the caller holds the interpreter's gate. Nothing the
    /// controller does or leaves undone makes a command last longer than its time-outs.
    /// </summary>
    internal sealed class EmbeddedController
    {
        public const ulong StepNanoseconds = 500_000_000;

        /// <summary>How long accesses fail at once after <see cref="MostTimeouts"/> commands in a row that timed out.</summary>
        public const ulong RestNanoseconds = 10_000_000_000;

        public const int MostTimeouts = 3;

        private const byte OutputFull = 0x01;       // a byte waits for us
        private const byte InputFull = 0x02;        // it has not taken our last byte
        private const byte EventPending = 0x20;
        private const byte NothingThere = 0xFF;     // what a bus reads as where nothing answers

        private const byte ReadCommand = 0x80;
        private const byte WriteCommand = 0x81;
        private const byte QueryCommand = 0x84;

        private const int SpaceBytes = 256;
        private const int MostLeftOver = 16;

        private readonly IControllerRegisters _registers;
        private int _timeouts;
        private ulong _restsUntil;

        public EmbeddedController(IControllerRegisters registers) => _registers = registers;

        /// <summary>Whether anything answers at the registers.</summary>
        public bool IsThere() => _registers.TryRead(status: true, out var status) && status != NothingThere;

        /// <summary>An access of an <c>EmbeddedControl</c> region, the lowest byte first.</summary>
        public AmlError Access(ulong address, int bytes, bool write, ref ulong value)
        {
            if (address > (ulong)(SpaceBytes - bytes))
                return AmlError.RegionLimit;
            ulong result = 0;
            for (var i = 0; i < bytes; i++)
            {
                var one = (byte)(value >> (8 * i));
                if (!TryCommand(write ? WriteCommand : ReadCommand, (byte)(address + (ulong)i), write, ref one))
                    return AmlError.NoAnswer;
                result |= (ulong)one << (8 * i);
            }

            if (!write)
                value = result;
            return AmlError.None;
        }

        /// <summary>Takes the next event's number, if the controller says that there is one. Number 0 is none.</summary>
        public bool TryQuery(out byte number)
        {
            number = 0;
            return !IsResting() && _registers.TryRead(status: true, out var status) && status != NothingThere && (status & EventPending) != 0
                && TryAskEvent(out number) && number != 0;
        }

        private bool TryCommand(byte command, byte address, bool write, ref byte value)
        {
            if (IsResting())
                return false;
            if (!TryLock())
                return Finish(false);
            // A write is over once its byte is taken; otherwise the next command could overtake it.
            var done = TryBegin(command) && TrySend(address) && (write ? TrySend(value) && TryWait(InputFull, 0) : TryReceive(out value));
            _registers.GiveLock();
            return Finish(done);
        }

        private bool TryAskEvent(out byte number)
        {
            number = 0;
            if (!TryLock())
                return Finish(false);
            var done = TryBegin(QueryCommand) && TryReceive(out number);
            _registers.GiveLock();
            return Finish(done);
        }

        private bool TryLock()
        {
            var start = _registers.Nanoseconds;
            while (!_registers.TryTakeLock())
            {
                var waited = _registers.Nanoseconds - start;
                if (waited >= StepNanoseconds)
                    return false;
                _registers.Pause(waited);
            }

            return true;
        }

        private bool IsResting() => _timeouts >= MostTimeouts && _registers.Nanoseconds < _restsUntil;

        private bool Finish(bool done)
        {
            _timeouts = done ? 0 : _timeouts < MostTimeouts ? _timeouts + 1 : _timeouts;
            if (_timeouts == MostTimeouts)
                _restsUntil = _registers.Nanoseconds + RestNanoseconds;
            return done;
        }

        private bool TryBegin(byte command)
        {
            if (!TryWait(InputFull, 0))
                return false;
            // A byte that came after its command timed out would be taken for this command's answer.
            for (var i = 0; ; i++)
            {
                if (!_registers.TryRead(status: true, out var status))
                    return false;
                if ((status & OutputFull) == 0)
                    break;
                if (i == MostLeftOver || !_registers.TryRead(status: false, out _))
                    return false;
            }

            return _registers.TryWrite(command: true, command);
        }

        private bool TrySend(byte value) => TryWait(InputFull, 0) && _registers.TryWrite(command: false, value);

        private bool TryReceive(out byte value)
        {
            value = 0;
            return TryWait(OutputFull, OutputFull) && _registers.TryRead(status: false, out value);
        }

        private bool TryWait(byte mask, byte wanted)
        {
            var start = _registers.Nanoseconds;
            while (true)
            {
                // The time first, so that one last look follows a long pause.
                var waited = _registers.Nanoseconds - start;
                if (!_registers.TryRead(status: true, out var status) || status == NothingThere)
                    return false;
                if ((status & mask) == wanted)
                    return true;
                if (waited >= StepNanoseconds)
                    return false;
                _registers.Pause(waited);
            }
        }
    }
}
