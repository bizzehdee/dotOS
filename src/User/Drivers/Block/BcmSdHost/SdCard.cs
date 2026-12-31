#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.Drivers.Block.BcmSdHost
{
    /// <summary>
    /// An SD card (#133; SD Physical Layer Simplified Specification, "SD Memory Card Functional Description"): found, asked what it is, and read and written. Up
    /// to 2 TB, at 25 MHz over four lines, which every card can do.
    /// </summary>
    internal sealed class SdCard
    {
        private const uint GoIdle = 0;
        private const uint AllSendIdentity = 2;
        private const uint SendAddress = 3;
        private const uint SetWidth = 6;                        // an application command
        private const uint Select = 7;
        private const uint SendCondition = 8;
        private const uint SendDescription = 9;
        private const uint StopTransmission = 12;
        private const uint SendStatus = 13;
        private const uint SetBlockLength = 16;
        private const uint ReadOne = 17;
        private const uint ReadMany = 18;
        private const uint WriteOne = 24;
        private const uint WriteMany = 25;
        private const uint Operate = 41;                        // an application command
        private const uint Application = 55;

        private const uint ConditionCheck = 0x1AA;              // 2.7 to 3.6 V, and a pattern that comes back
        private const uint Voltages = 0x00FF_8000;
        private const uint HighCapacity = 1u << 30;
        private const uint PoweredUp = 1u << 31;
        private const uint FourLines = 2;
        private const uint StatusErrors = 0xFDF9_8008;          // of a card's status, all that says a command was not carried out
        private const uint OutOfRange = 1u << 31;
        private const uint ReadyForData = 1 << 8;
        private const int StateShift = 9;
        private const uint StateMask = 0xF;
        private const uint StateTransfer = 4;

        private const uint IdentifyHertz = 400_000;
        private const uint TransferHertz = 25_000_000;
        private const int IdleMilliseconds = 2;                 // 74 clocks and more
        private const int PowerUpMilliseconds = 1000;
        private const int PowerUpStep = 10;
        private const int BusyMilliseconds = 1000;              // the specification has 500 as the most for a write

        private readonly SdHost _host;
        private readonly Action<int> _sleep;
        private readonly uint[] _identity = new uint[4];
        private uint _address;
        private bool _isByBlock;

        private SdCard(SdHost host, Action<int> sleep)
        {
            _host = host;
            _sleep = sleep;
        }

        /// <summary>How many of <see cref="SdHost.BlockBytes"/>.</summary>
        public ulong Blocks { get; private set; }

        /// <summary>Whether the card itself refuses writes. No board says how the switch on a full-size card is.</summary>
        public bool IsReadOnly { get; private set; }

        /// <summary>The maker's name for the product: five characters.</summary>
        public string Name { get; private set; } = string.Empty;

        /// <summary><see cref="Status.TimedOut"/> without a card, <see cref="Status.NotImplemented"/> for one this does not know.</summary>
        public static Status Find(SdHost host, Action<int> sleep, out SdCard? card)
        {
            card = null;
            var found = new SdCard(host, sleep);
            var status = found.Start();
            if (status == Status.Ok)
                card = found;
            return status;
        }

        public bool IsSameAs(SdCard other)
        {
            for (var i = 0; i < _identity.Length; i++)
            {
                if (_identity[i] != other._identity[i])
                    return false;
            }

            return true;
        }

        /// <summary>Whether it is still there, and is not busy.</summary>
        public Status Check() => WaitUntilReady();

        public Status Read(ulong block, Span<byte> data) => Transfer(block, data, isRead: true);

        /// <summary>After Ok the card has it for good.</summary>
        public Status Write(ulong block, Span<byte> data) => Transfer(block, data, isRead: false);

        private Status Transfer(ulong block, Span<byte> data, bool isRead)
        {
            var isMany = data.Length > SdHost.BlockBytes;
            var argument = (uint)(_isByBlock ? block : block * SdHost.BlockBytes);
            var status = isRead ? _host.Read(isMany ? ReadMany : ReadOne, argument, data) : _host.Write(isMany ? WriteMany : WriteOne, argument, data);
            // What a card did not like of the command is in its answer; what went wrong later, in the one to what stops it and to what asks for its state.
            var refused = status == Status.Ok ? Judge() : status;
            // A write goes on until its last block has left the controller.
            if (refused == Status.Ok && !isRead)
                refused = _host.Settle(isRead);
            if (isMany || refused != Status.Ok)
            {
                var stopped = _host.Send(StopTransmission, 0, SdReply.Short);
                // One that is not in a transfer does not answer this.
                // A card that was read to its end may say that it was asked for more.
                if (stopped == Status.Ok && refused == Status.Ok)
                    refused = Judge(isRead ? StatusErrors & ~OutOfRange : StatusErrors);
                else if (refused == Status.Ok)
                    refused = stopped;
            }

            var settled = _host.Settle(isRead);
            var ready = WaitUntilReady();
            return refused != Status.Ok ? refused : settled != Status.Ok ? settled : ready;
        }

        private Status WaitUntilReady()
        {
            for (var waited = 0; ; waited++)
            {
                var status = Ask(SendStatus, _address);
                if (status != Status.Ok)
                    return status;
                var answer = _host.Answer(0);
                if ((answer & ReadyForData) != 0 && (answer >> StateShift & StateMask) == StateTransfer)
                    return Status.Ok;
                if (waited == BusyMilliseconds)
                    return Status.TimedOut;
                _sleep(1);
            }
        }

        private Status Start()
        {
            _host.Reset();
            _host.SetClock(IdentifyHertz);
            _sleep(IdleMilliseconds);
            var status = _host.Send(GoIdle, 0, SdReply.None);
            if (status != Status.Ok)
                return status;
            // A card from before version 2 does not answer.
            var isNew = _host.Send(SendCondition, ConditionCheck, SdReply.Short) == Status.Ok;
            if (isNew && (_host.Answer(0) & 0xFFF) != ConditionCheck)
                return Status.NotImplemented;
            status = PowerUp(isNew);
            if (status != Status.Ok)
                return status;

            status = _host.Send(AllSendIdentity, 0, SdReply.Long);
            if (status != Status.Ok)
                return status;
            for (var i = 0; i < _identity.Length; i++)
                _identity[i] = _host.Answer(i);
            Name = NameOf(_identity);
            status = _host.Send(SendAddress, 0, SdReply.Short);
            if (status != Status.Ok)
                return status;
            _address = _host.Answer(0) & 0xFFFF_0000;

            status = _host.Send(SendDescription, _address, SdReply.Long);
            if (status != Status.Ok)
                return status;
            if (!ReadDescription())
                return Status.NotImplemented;
            status = Ask(Select, _address);
            if (status == Status.Ok)
                status = WaitUntilReady();
            if (status == Status.Ok)
                status = Ask(Application, _address);
            if (status == Status.Ok)
                status = Ask(SetWidth, FourLines);
            if (status == Status.Ok && !_isByBlock)
                status = Ask(SetBlockLength, SdHost.BlockBytes);
            if (status != Status.Ok)
                return status;
            _host.UseFourLines();
            _host.SetClock(TransferHertz);
            return WaitUntilReady();
        }

        private Status PowerUp(bool isNew)
        {
            for (var waited = 0; waited <= PowerUpMilliseconds; waited += PowerUpStep)
            {
                var status = _host.Send(Application, 0, SdReply.Short);
                if (status == Status.Ok)
                    status = _host.Send(Operate, Voltages | (isNew ? HighCapacity : 0), SdReply.Unchecked);
                if (status != Status.Ok)
                    return status;
                var condition = _host.Answer(0);
                if ((condition & PoweredUp) != 0)
                {
                    _isByBlock = (condition & HighCapacity) != 0;
                    return Status.Ok;
                }

                _sleep(PowerUpStep);
            }

            return Status.TimedOut;
        }

        // The CSD register, of which there are two versions.
        private bool ReadDescription()
        {
            var version = Bits(126, 2);
            if (version == 0)
            {
                var blockShift = (int)Bits(80, 4);
                if (blockShift is < 9 or > 11)
                    return false;
                var size = Bits(73, 1) << 11 | Bits(62, 11);
                Blocks = (ulong)(size + 1) << (int)(Bits(47, 3) + 2) << (blockShift - 9);
            }
            else if (version == 1)
            {
                Blocks = ((ulong)Bits(48, 22) + 1) << 10;
            }
            else
            {
                return false;
            }

            IsReadOnly = Bits(12, 2) != 0;
            return true;
        }

        // At most 31 of the last answer's 128 bits.
        private uint Bits(int first, int count)
        {
            var word = first / 32;
            ulong value = _host.Answer(word);
            if (word < 3)
                value |= (ulong)_host.Answer(word + 1) << 32;
            return (uint)(value >> (first % 32)) & (1u << count) - 1;
        }

        private static string NameOf(uint[] identity)
        {
            var name = new char[5];
            for (var i = 0; i < name.Length; i++)
            {
                var bit = 96 - i * 8;
                var character = (char)(byte)(identity[bit / 32] >> (bit % 32));
                name[i] = character is > ' ' and < (char)127 ? character : ' ';
            }

            return new string(name).Trim();
        }

        private Status Ask(uint command, uint argument)
        {
            var status = _host.Send(command, argument, SdReply.Short);
            return status == Status.Ok ? Judge() : status;
        }

        private Status Judge(uint errors = StatusErrors) => (_host.Answer(0) & errors) == 0 ? Status.Ok : Status.DeviceError;
    }
}
