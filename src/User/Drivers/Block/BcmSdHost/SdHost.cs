#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.Drivers.Block.BcmSdHost
{
    /// <summary>What a card answers a command with (SD Physical Layer, "Responses").</summary>
    internal enum SdReply
    {
        None,

        Short,

        /// <summary>A short one without a checksum, which the controller calls wrong.</summary>
        Unchecked,

        Long,
    }

    /// <summary>
    /// The BCM2835's own SD host controller (#133), to which the shim switched the card's pins. Broadcom never described it; <c>research/index.md</c> says where
    /// this is from. The CPU moves the data through a buffer of 16 words: while that is full or empty the controller stops the card's clock, so nothing is lost
    /// when the driver is late. It is looked at rather than waited for: a request is over soon, or the card is busy for milliseconds.
    /// </summary>
    internal sealed class SdHost
    {
        public const int BlockBytes = 512;

        private const ulong Command = 0x00;
        private const ulong Argument = 0x04;
        private const ulong Timeout = 0x08;
        private const ulong Divider = 0x0C;
        private const ulong Response = 0x10;                    // four words, the lowest first
        private const ulong HostStatus = 0x20;
        private const ulong Power = 0x30;
        private const ulong Machine = 0x34;
        private const ulong Configuration = 0x38;
        private const ulong ByteCount = 0x3C;
        private const ulong Data = 0x40;
        private const ulong BlockCount = 0x50;

        private const uint New = 0x8000;
        private const uint Failed = 0x4000;
        private const uint NoResponse = 0x400;
        private const uint LongResponse = 0x200;
        private const uint WriteCommand = 0x80;
        private const uint ReadCommand = 0x40;

        private const uint TransferTimedOut = 0x80;
        private const uint CommandTimedOut = 0x40;
        private const uint DataChecksum = 0x20;
        private const uint CommandChecksum = 0x10;
        private const uint BufferError = 0x08;
        private const uint Errors = TransferTimedOut | CommandTimedOut | DataChecksum | CommandChecksum | BufferError;
        private const uint AllStatus = 0x7F8;

        private const uint StateMask = 0xF;
        private const uint StateIdentify = 0;
        private const uint StateData = 1;
        private const uint StateReadWait = 4;
        private const uint StateWriteStart = 10;
        private const uint ForceDataState = 1 << 19;
        private const int CountShift = 4;
        private const uint CountMask = 0x1F;
        private const uint ThresholdMask = 0x1F << 9 | 0x1F << 14;
        private const uint Thresholds = 4 << 9 | 4 << 14;       // the chip loses data with others
        private const int BufferWords = 16;

        private const uint OneDivider = 1 << 3;                 // "slow card": the divider counts at any speed
        private const uint WideInside = 1 << 1;
        private const uint WideOutside = 1 << 2;

        /// <summary>
        /// What the card's <c>config.txt</c> has the VideoCore run its core clock at (#129): the most on these boards, unless they are told to go faster. With
        /// another <c>config.txt</c> it can be less, and only the VideoCore knows; the card is then slower than it might be, which every card allows.
        /// </summary>
        private const uint CoreHertz = 400_000_000;
        private const uint MaxDivider = 0x7FF;

        private const ulong Microsecond = 1000;
        private const ulong SpinNanoseconds = 300 * Microsecond;
        private const ulong CommandNanoseconds = 100_000 * Microsecond;
        private const ulong TransferNanoseconds = 1_000_000 * Microsecond;
        private const int PowerMilliseconds = 20;

        private readonly RegisterBlock _registers;
        private readonly Func<ulong> _nanoseconds;
        private readonly Action<int> _sleep;
        private uint _configuration = OneDivider | WideInside;

        /// <param name="sleep">For so many milliseconds.</param>
        public SdHost(RegisterBlock registers, Func<ulong> nanoseconds, Action<int> sleep)
        {
            _registers = registers;
            _nanoseconds = nanoseconds;
            _sleep = sleep;
        }

        /// <summary>From any state to one line of data and the clock for finding out what card there is.</summary>
        public void Reset()
        {
            _registers.Write32(Power, 0);
            _registers.Write32(Command, 0);
            _registers.Write32(Argument, 0);
            _registers.Write32(HostStatus, AllStatus);
            _registers.Write32(Configuration, 0);
            _registers.Write32(ByteCount, 0);
            _registers.Write32(BlockCount, 0);
            _registers.Write32(Machine, (_registers.Read32(Machine) & ~ThresholdMask) | Thresholds);
            _sleep(PowerMilliseconds);
            _registers.Write32(Power, 1);
            _sleep(PowerMilliseconds);
            _configuration = OneDivider | WideInside;
            _registers.Write32(Configuration, _configuration);
        }

        public void SetClock(uint hertz)
        {
            var divisor = (CoreHertz + hertz - 1) / hertz;
            divisor = divisor < 2 ? 0 : divisor - 2;
            _registers.Write32(Divider, divisor > MaxDivider ? MaxDivider : divisor);
            _registers.Write32(Timeout, hertz / 2);             // half a second
        }

        public void UseFourLines()
        {
            _configuration |= WideOutside;
            _registers.Write32(Configuration, _configuration);
        }

        /// <summary><see cref="Status.TimedOut"/> when no card answers, <see cref="Status.DeviceError"/> when the answer is damaged.</summary>
        public Status Send(uint command, uint argument, SdReply reply)
        {
            _registers.Write32(HostStatus, Errors);
            _registers.Write32(Argument, argument);
            _registers.Write32(Command, New | command | (reply == SdReply.None ? NoResponse : reply == SdReply.Long ? LongResponse : 0));
            return Finish(reply);
        }

        /// <summary>Word <paramref name="index"/> of the last answer, the lowest first; a short one has only word 0.</summary>
        public uint Answer(int index) => _registers.Read32(Response + (ulong)index * 4);

        public Status Read(uint command, uint argument, Span<byte> data) => Transfer(command | ReadCommand, argument, data, isRead: true);

        public Status Write(uint command, uint argument, Span<byte> data) => Transfer(command | WriteCommand, argument, data, isRead: false);

        /// <summary>After the last block, and after what stopped a run of them: the controller takes commands again.</summary>
        public Status Settle(bool isRead)
        {
            var parked = isRead ? StateReadWait : StateWriteStart;
            var isDone = Wait(() =>
            {
                var machine = _registers.Read32(Machine);
                var state = machine & StateMask;
                if (state == parked)
                    _registers.Write32(Machine, machine | ForceDataState);
                return state == parked || state == StateData || state == StateIdentify;
            }, TransferNanoseconds);
            return isDone ? Status.Ok : Status.TimedOut;
        }

        private Status Transfer(uint command, uint argument, Span<byte> data, bool isRead)
        {
            _registers.Write32(ByteCount, BlockBytes);
            _registers.Write32(BlockCount, (uint)(data.Length / BlockBytes));
            var status = Send(command, argument, SdReply.Short);
            var at = 0;
            while (status == Status.Ok && at < data.Length)
            {
                var words = 0;
                if (!Wait(() => (words = Ready(isRead)) != 0 || HasFailed, TransferNanoseconds))
                    return Status.TimedOut;
                if (HasFailed)
                    return Failure();
                for (; words > 0 && at < data.Length; words--, at += 4)
                {
                    if (isRead)
                        Put(data, at, _registers.Read32(Data));
                    else
                        _registers.Write32(Data, Get(data, at));
                }
            }

            return status != Status.Ok ? status : HasFailed ? Failure() : Status.Ok;
        }

        // How many words can be read, or written.
        private int Ready(bool isRead)
        {
            var count = (int)(_registers.Read32(Machine) >> CountShift & CountMask);
            return isRead ? count : BufferWords - count;
        }

        private bool HasFailed => (_registers.Read32(HostStatus) & Errors) != 0;

        private Status Finish(SdReply reply)
        {
            if (!Wait(() => (_registers.Read32(Command) & New) == 0, CommandNanoseconds))
                return Status.TimedOut;
            if ((_registers.Read32(Command) & Failed) == 0)
                return Status.Ok;
            var errors = _registers.Read32(HostStatus) & Errors;
            if (reply == SdReply.Unchecked && errors == CommandChecksum)
            {
                _registers.Write32(HostStatus, Errors);
                return Status.Ok;
            }

            return Failure();
        }

        private Status Failure()
        {
            var errors = _registers.Read32(HostStatus);
            _registers.Write32(HostStatus, Errors);
            return (errors & (CommandTimedOut | TransferTimedOut)) != 0 ? Status.TimedOut : Status.DeviceError;
        }

        // Most of it is over in microseconds.
        private bool Wait(Func<bool> isDone, ulong nanoseconds)
        {
            var start = _nanoseconds();
            while (!isDone())
            {
                var waited = _nanoseconds() - start;
                if (waited >= nanoseconds)
                    return isDone();
                if (waited >= SpinNanoseconds)
                    _sleep(1);
            }

            return true;
        }

        private static uint Get(Span<byte> data, int at) => (uint)(data[at] | data[at + 1] << 8 | data[at + 2] << 16 | data[at + 3] << 24);

        private static void Put(Span<byte> data, int at, uint word)
        {
            data[at] = (byte)word;
            data[at + 1] = (byte)(word >> 8);
            data[at + 2] = (byte)(word >> 16);
            data[at + 3] = (byte)(word >> 24);
        }
    }
}
