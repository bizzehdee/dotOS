#nullable enable
using System;

namespace DotOS.Drivers.Pci
{
    /// <summary>What a port asks for after a look at it (<see cref="PciePort.Step"/>).</summary>
    internal enum PortRequest
    {
        None,

        /// <summary>Something came or went: the slot behind the port is to be compared with what is known.</summary>
        Check,

        /// <summary>Somebody pressed the slot's button: what is in it is to be ejected.</summary>
        Eject,
    }

    /// <summary>
    /// A PCI Express port with a hot-plug slot (#72; ICH9 datasheet §20.1.24 to §20.1.33), which the system deals with itself. A card is
    /// looked at only once it has power, its link is up and it has had time to start; one that went is reported at once. The slot's
    /// status keeps no order of events, so every change of presence or link while a card is in use counts as its removal: it may be
    /// another card by now. Not thread-safe. Pure over the port's configuration space, for the host tests.
    /// </summary>
    internal sealed class PciePort
    {
        public const byte Capability = 0x10;

        // From the capability's start.
        private const ulong FlagsAt = 0x02;
        private const ulong LinkCapabilitiesAt = 0x0C;
        private const ulong LinkStatusAt = 0x12;
        private const ulong SlotCapabilitiesAt = 0x14;
        private const ulong SlotControlAt = 0x18;
        private const ulong SlotStatusAt = 0x1A;

        private const ushort HasSlot = 1 << 8;
        private const uint ReportsLink = 1 << 20;
        private const ushort LinkActive = 1 << 13;

        private const uint HasButton = 1 << 0;
        private const uint HasPowerController = 1 << 1;
        private const uint IsHotPlug = 1 << 6;

        private const ushort ButtonPressed = 1 << 0;
        private const ushort PowerFault = 1 << 1;
        private const ushort PresenceChanged = 1 << 3;
        private const ushort CommandDone = 1 << 4;
        private const ushort IsPresent = 1 << 6;
        private const ushort LinkChanged = 1 << 8;
        private const ushort Events = ButtonPressed | PowerFault | PresenceChanged | CommandDone | LinkChanged;

        private const ushort EventInterrupts = ButtonPressed | PresenceChanged | LinkChanged << 4;
        private const ushort InterruptsOn = 1 << 5;
        private const ushort IndicatorMask = 3 << 8;
        private const ushort IndicatorOn = 1 << 8;
        private const ushort IndicatorBlinks = 2 << 8;
        private const ushort IndicatorOff = 3 << 8;
        private const ushort PowerOff = 1 << 10;

        private const int MostLooks = 8;
        private const ulong Millisecond = 1_000_000;
        private const ulong LinkNanoseconds = 1_000 * Millisecond;
        private const ulong SettleNanoseconds = 100 * Millisecond;      // before a card's configuration space may be read
        private const ulong DischargeNanoseconds = 1_000 * Millisecond; // before a slot that lost its power gets it again
        private const ulong CommandNanoseconds = 1_000 * Millisecond;
        private const ulong CommandLookNanoseconds = 10 * Millisecond;

        private readonly RegisterBlock _space;
        private readonly ulong _at;
        private readonly bool _reportsLink;
        private readonly bool _hasButton;
        private readonly bool _hasPowerController;
        private readonly Action<string> _log;
        private State _state;
        private ulong _since;               // when the state began, or when the slot lost its power
        private ulong _linkSince;           // when the link came up; 0 while it is down
        private ulong _commandUntil;        // until when the slot may be busy with the last command; 0 when it is not
        private int _wanted = -1;           // the control bits that wait for it, or -1

        private PciePort(RegisterBlock space, ulong at, Action<string> log)
        {
            _space = space;
            _at = at;
            _log = log;
            var slot = space.Read32(at + SlotCapabilitiesAt);
            _hasButton = (slot & HasButton) != 0;
            _hasPowerController = (slot & HasPowerController) != 0;
            _reportsLink = (space.Read32(at + LinkCapabilitiesAt) & ReportsLink) != 0;
        }

        private enum State
        {
            /// <summary>Nothing in it, or not yet powered.</summary>
            Empty,

            /// <summary>Powered, and waiting for the link and the card.</summary>
            Starting,

            On,

            /// <summary>The system is letting go of the card.</summary>
            Ejecting,

            /// <summary>A card is in it that is not used: it was ejected, or its link did not come up. Until it is changed, or the button pressed.</summary>
            Resting,
        }

        /// <summary>Whether a card is in use, or being let go.</summary>
        public bool IsOn => _state is State.On or State.Ejecting;

        /// <summary>Whether the port whose capability is at <paramref name="at"/> has a hot-plug slot.</summary>
        public static bool HasHotPlugSlot(RegisterBlock space, ulong at) =>
            at != 0 && (space.Read16(at + FlagsAt) & HasSlot) != 0 && (space.Read32(at + SlotCapabilitiesAt) & IsHotPlug) != 0;

        /// <summary>
        /// Takes the slot over at <paramref name="now"/>. A card that is there with its link up has been enumerated with the rest;
        /// <see cref="Step"/> brings any other up.
        /// </summary>
        public static PciePort Open(RegisterBlock space, ulong at, ulong now, Action<string> log, bool interrupts)
        {
            var port = new PciePort(space, at, log);
            var status = space.Read16(at + SlotStatusAt);
            space.Write16(at + SlotStatusAt, (ushort)(status & Events));
            var hasCard = (status & IsPresent) != 0;
            var isPowered = !port._hasPowerController || (space.Read16(at + SlotControlAt) & PowerOff) == 0;
            port._state = hasCard && isPowered && port.IsLinkUp ? State.On : State.Empty;
            port._since = now;
            port.Command(now, port._state == State.On ? IndicatorOn : (ushort)(IndicatorOff | PowerOff), interrupts);
            return port;
        }

        /// <summary>
        /// Looks at the slot, after an interrupt or when <paramref name="wait"/> has passed, which is 0 when only an interrupt matters.
        /// </summary>
        public PortRequest Step(ulong now, out ulong wait)
        {
            wait = 0;
            // Until it says nothing new: it interrupts only when its first event comes, not for one that joins others.
            ushort status = 0;
            for (var looks = 0; looks < MostLooks; looks++)
            {
                var seen = _space.Read16(_at + SlotStatusAt);
                if (seen == ushort.MaxValue)
                    return PortRequest.None;    // the port itself is gone
                status = (ushort)(status & Events | seen);
                if ((seen & Events) == 0)
                    break;
                _space.Write16(_at + SlotStatusAt, (ushort)(seen & Events));
            }

            if ((status & CommandDone) != 0)
                _commandUntil = 0;
            var hasCard = (status & IsPresent) != 0;
            var request = Advance(now, hasCard, (status & PresenceChanged) != 0, (status & LinkChanged) != 0, (status & ButtonPressed) != 0 && _hasButton, (status & PowerFault) != 0, ref wait);
            SendWanted(now, ref wait);
            return request;
        }

        /// <summary>What <see cref="PortRequest.Eject"/> asked for, or somebody else did, is done: the card can be taken out.</summary>
        public void Ejected(ulong now)
        {
            if (!IsOn)
                return;
            Enter(State.Resting, now);
            Command(now, IndicatorOff | PowerOff);
        }

        /// <summary>Lets go of the port, whose card stays as it is; it interrupts no more.</summary>
        public void Close() =>
            _space.Write16(_at + SlotControlAt, (ushort)(_space.Read16(_at + SlotControlAt) & ~(InterruptsOn | EventInterrupts)));

        /// <summary>
        /// After the machine slept (#109), which took the port's settings: the slot of a card that was in use has its power again. The card can be used
        /// once <see cref="HasSettled"/>.
        /// </summary>
        public void Resume(ulong now, bool interrupts)
        {
            _commandUntil = 0;
            Command(now, IsOn ? IndicatorOn : (ushort)(IndicatorOff | PowerOff), interrupts);
        }

        /// <summary>Whether the card that was in use before the sleep has its link, or none was, or it is not there any more.</summary>
        public bool HasSettled => !IsOn || IsLinkUp || (_space.Read16(_at + SlotStatusAt) & IsPresent) == 0;

        /// <summary>What the port reported while everything started again says nothing about the card. One that went is noticed all the same.</summary>
        public void Settle() => _space.Write16(_at + SlotStatusAt, Events);

        /// <summary>The card is still in use, and stays.</summary>
        public void NotEjected(ulong now)
        {
            if (_state != State.Ejecting)
                return;
            _state = State.On;
            Command(now, IndicatorOn);
        }

        private bool IsLinkUp => !_reportsLink || (_space.Read16(_at + LinkStatusAt) & LinkActive) != 0;

        private PortRequest Advance(ulong now, bool hasCard, bool isMoved, bool hasLinkChanged, bool isPressed, bool hasFault, ref ulong wait)
        {
            switch (_state)
            {
                case State.On or State.Ejecting:
                    if (hasCard && !isMoved && !hasLinkChanged && IsLinkUp)
                    {
                        if (!isPressed || _state == State.Ejecting)
                            return PortRequest.None;
                        _state = State.Ejecting;
                        Command(now, IndicatorBlinks);
                        return PortRequest.Eject;
                    }

                    // Without power at once, so that whatever is in it now starts from the beginning.
                    Enter(State.Empty, now);
                    Command(now, IndicatorOff | PowerOff);
                    wait = hasCard ? DischargeNanoseconds : 0;
                    return PortRequest.Check;
                case State.Resting:
                    // Its link went down with the power, which says nothing.
                    if (hasCard && !isMoved && !isPressed)
                        return PortRequest.None;
                    _state = State.Empty;       // since when it has had no power stays
                    goto case State.Empty;
                case State.Empty:
                    if (!hasCard)
                        return PortRequest.None;
                    if (_hasPowerController && now - _since < DischargeNanoseconds)
                    {
                        wait = DischargeNanoseconds - (now - _since);
                        return PortRequest.None;
                    }

                    Enter(State.Starting, now);
                    Command(now, IndicatorBlinks);
                    wait = SettleNanoseconds;
                    return PortRequest.None;
                default:
                    return Start(now, hasCard, isMoved || hasLinkChanged, hasFault, ref wait);
            }
        }

        private PortRequest Start(ulong now, bool hasCard, bool isChanged, bool hasFault, ref ulong wait)
        {
            if (!hasCard)
            {
                Enter(State.Empty, now);
                Command(now, IndicatorOff | PowerOff);
                return PortRequest.None;
            }

            if (!IsLinkUp || hasFault)
            {
                _linkSince = 0;
                if (!hasFault && now - _since < LinkNanoseconds)
                {
                    wait = SettleNanoseconds;
                    return PortRequest.None;
                }

                _log(hasFault ? "the card in the slot has a power fault" : "the card in the slot does not answer");
                Enter(State.Resting, now);
                Command(now, IndicatorOff | PowerOff);
                return PortRequest.None;
            }

            // It may be another card since the last look.
            _linkSince = _linkSince == 0 || isChanged ? now : _linkSince;
            if (now - _linkSince < SettleNanoseconds)
            {
                wait = SettleNanoseconds - (now - _linkSince);
                return PortRequest.None;
            }

            Enter(State.On, now);
            Command(now, IndicatorOn);
            return PortRequest.Check;
        }

        private void Enter(State state, ulong now)
        {
            _state = state;
            _since = now;
            _linkSince = 0;
        }

        // The slot takes one command at a time and says when it is done with it, or never does: some ports do not.
        private void Command(ulong now, ushort bits, bool? interrupts = null)
        {
            if (interrupts == true)
                _wanted = bits | InterruptsOn | EventInterrupts;
            else
                _wanted = bits | (interrupts == null ? _space.Read16(_at + SlotControlAt) & (InterruptsOn | EventInterrupts) : 0);
            ulong wait = 0;
            SendWanted(now, ref wait);
        }

        private void SendWanted(ulong now, ref ulong wait)
        {
            if (_wanted < 0)
                return;
            if (_commandUntil != 0 && now < _commandUntil)
            {
                wait = wait == 0 || CommandLookNanoseconds < wait ? CommandLookNanoseconds : wait;
                return;
            }

            const ushort ours = IndicatorMask | PowerOff | InterruptsOn | EventInterrupts;
            var control = _space.Read16(_at + SlotControlAt);
            var bits = _hasPowerController ? _wanted : _wanted & ~PowerOff;
            var next = (ushort)((control & ~ours) | bits);
            _wanted = -1;
            if (next == control)
                return;
            _commandUntil = now + CommandNanoseconds;
            // Left from the command before, it would be taken for this one's.
            _space.Write16(_at + SlotStatusAt, CommandDone);
            _space.Write16(_at + SlotControlAt, next);
        }
    }
}
