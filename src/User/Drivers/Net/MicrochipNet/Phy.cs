#nullable enable
using DotOS.Abi;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>What the two ends of the cable agreed on.</summary>
    internal readonly struct LinkState
    {
        public LinkState(int megabits, bool isFull, bool hasPause)
        {
            Megabits = megabits;
            IsFull = isFull;
            HasPause = hasPause;
        }

        /// <summary>0 without a link.</summary>
        public int Megabits { get; }

        public bool IsFull { get; }

        /// <summary>Each may ask the other to wait.</summary>
        public bool HasPause { get; }

        public bool IsSame(LinkState other) => Megabits == other.Megabits && IsFull == other.IsFull && HasPause == other.HasPause;
    }

    /// <summary>
    /// The part of a chip that drives the cable (#134), through the registers that IEEE 802.3 clause 22 gives every such part. In both chips it is the
    /// one at address 1, and the way to it is the same.
    /// </summary>
    internal sealed class Phy
    {
        private const uint Address = 1 << 11;
        private const int RegisterShift = 6;
        private const uint WriteBit = 2;
        private const uint Busy = 1;

        private const uint Control = 0;
        private const uint ControlReset = 1 << 15;
        private const uint ControlNegotiate = 1 << 12;
        private const uint ControlRestart = 1 << 9;
        private const uint State = 1;
        private const uint StateNegotiated = 1 << 5;
        private const uint StateLink = 1 << 2;
        private const uint Offer = 4;
        private const uint Partner = 5;
        private const uint Pause = 1 << 10;
        private const uint Full100 = 1 << 8;
        private const uint Half100 = 1 << 7;
        private const uint Full10 = 1 << 6;
        private const uint Half10 = 1 << 5;
        private const uint Ethernet = 1;
        private const uint GigabitOffer = 9;
        private const uint Full1000 = 1 << 9;
        private const uint GigabitPartner = 10;
        private const uint PartnerFull1000 = 1 << 11;

        private const int Gigabit = 1000;

        private readonly ChipRegisters _registers;
        private readonly uint _access;
        private readonly uint _data;
        private readonly bool _hasGigabit;

        /// <param name="access">The chip's register that says what is wanted.</param>
        /// <param name="data">The one with what is read or written.</param>
        public Phy(ChipRegisters registers, uint access, uint data, bool hasGigabit)
        {
            _registers = registers;
            _access = access;
            _data = data;
            _hasGigabit = hasGigabit;
        }

        /// <summary>Resets it and has it negotiate. Half duplex at a gigabit is not offered: nothing has it.</summary>
        public Status Start()
        {
            var status = Write(Control, ControlReset);
            var isReset = false;
            // Each look takes a few requests, and so some time. The standard gives it half a second.
            for (var i = 0; i < 500 && status == Status.Ok && !isReset; i++)
            {
                status = Read(Control, out var control);
                isReset = (control & ControlReset) == 0;
            }

            if (status == Status.Ok && !isReset)
                status = Status.TimedOut;
            if (status == Status.Ok)
                status = Write(Offer, Pause | Full100 | Half100 | Full10 | Half10 | Ethernet);
            if (status == Status.Ok && _hasGigabit)
                status = Write(GigabitOffer, Full1000);
            return status == Status.Ok ? Write(Control, ControlNegotiate | ControlRestart) : status;
        }

        public Status Look(out LinkState link)
        {
            link = default;
            // It keeps a loss of the link until it was read once.
            var status = Read(State, out var state);
            if (status == Status.Ok && (state & StateLink) == 0)
                status = Read(State, out state);
            if (status != Status.Ok || (state & (StateLink | StateNegotiated)) != (StateLink | StateNegotiated))
                return status;
            uint gigabit = 0;
            if (_hasGigabit)
                status = Read(GigabitPartner, out gigabit);
            uint partner = 0;
            if (status == Status.Ok)
                status = Read(Partner, out partner);
            if (status != Status.Ok)
                return status;
            var isFull = (gigabit & PartnerFull1000) != 0 || (partner & Full100) != 0 || ((partner & Half100) == 0 && (partner & Full10) != 0);
            var megabits = (gigabit & PartnerFull1000) != 0 ? Gigabit : (partner & (Full100 | Half100)) != 0 ? 100 : 10;
            link = new LinkState(megabits, isFull, isFull && (partner & Pause) != 0);
            return Status.Ok;
        }

        private Status Read(uint register, out uint value)
        {
            value = 0;
            var status = Ask(register, 0);
            if (status == Status.Ok)
                status = _registers.Read(_data, out value);
            value &= 0xFFFF;
            return status;
        }

        private Status Write(uint register, uint value)
        {
            var status = _registers.Write(_data, value);
            return status == Status.Ok ? Ask(register, WriteBit) : status;
        }

        private Status Ask(uint register, uint direction)
        {
            var status = _registers.Write(_access, Address | register << RegisterShift | direction | Busy);
            return status == Status.Ok ? _registers.Await(_access, Busy, 0, out _) : status;
        }
    }
}
