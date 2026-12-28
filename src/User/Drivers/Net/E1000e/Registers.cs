#nullable enable

namespace DotKernel.Drivers.Net.E1000e
{
    /// <summary>The registers of an 82574 that the driver uses, and their bits (research/index.md, "Intel 82574").</summary>
    internal static class Registers
    {
        public const ulong Control = 0x0000;
        public const uint ControlMasterDisable = 1u << 2;
        public const uint ControlLinkUp = 1u << 6;
        public const uint ControlForceSpeed = 1u << 11;
        public const uint ControlForceDuplex = 1u << 12;
        public const uint ControlReset = 1u << 26;
        public const uint ControlReserved29 = 1u << 29;             // to be 0

        public const ulong State = 0x0008;
        public const uint StateLinkUp = 1u << 1;
        public const int StateSpeedShift = 6;
        public const uint StateMasterEnable = 1u << 19;

        public const ulong Eeprom = 0x0010;
        public const uint EepromLoaded = 1u << 9;

        public const ulong ExtendedControl = 0x0018;
        public const uint ExtendedReserved22 = 1u << 22;            // to be 1
        public const uint ExtendedReserved23 = 1u << 23;            // to be 0
        public const uint ExtendedDriverLoaded = 1u << 28;

        public const ulong Phy = 0x0020;
        public const int PhyRegisterShift = 16;
        public const uint PhyFirst = 1u << 21;
        public const uint PhyWrite = 1u << 26;
        public const uint PhyRead = 1u << 27;
        public const uint PhyReady = 1u << 28;
        public const uint PhyError = 1u << 30;

        public const ulong Cause = 0x00C0;
        public const ulong Throttle = 0x00C4;                       // in 256 ns
        public const ulong MaskSet = 0x00D0;
        public const ulong MaskClear = 0x00D8;
        public const uint CauseSent = 1u << 0;
        public const uint CauseLink = 1u << 2;
        public const uint CauseFewBuffers = 1u << 4;
        public const uint CauseOverrun = 1u << 6;
        public const uint CauseReceived = 1u << 7;

        public const ulong ReceiveControl = 0x0100;
        public const uint ReceiveEnable = 1u << 1;
        public const uint ReceiveAllMulticast = 1u << 4;
        public const uint ReceiveBroadcast = 1u << 15;
        public const uint ReceiveStripCrc = 1u << 26;               // buffers of 2048 bytes: the size's bits are 0

        public const ulong SendControl = 0x0400;
        public const uint SendEnable = 1u << 1;
        public const uint SendPad = 1u << 3;
        public const uint SendCollisions = 0x003F_FFF0;
        public const uint SendUsualCollisions = 15u << 4 | 63u << 12;
        public const uint SendAgainWhenLate = 1u << 24;

        public const ulong Ownership = 0x0F00;
        public const uint OwnershipOfPhy = 1u << 5;

        // The first ring each way: its address, its bytes, and the descriptors where the card and the driver are.
        public const ulong ReceiveRing = 0x2800;
        public const ulong SendRing = 0x3800;
        public const ulong RingLow = 0x00;
        public const ulong RingHigh = 0x04;
        public const ulong RingBytes = 0x08;
        public const ulong RingHead = 0x10;
        public const ulong RingTail = 0x18;
        public const ulong RingControl = 0x28;
        public const uint RingControlThresholds = 0x003F_3F3F;
        public const uint RingControlEach = 1u << 24 | 1u << 16;    // counted in descriptors, each written back at once
        public const uint RingControlReserved22 = 1u << 22;         // to be 1 in both of the rings for sending

        public const ulong SecondSendRing = 0x3900;
        public const ulong SendArbitration = 0x3840;
        public const uint SendArbitrationReserved = 0xFu << 27;     // to be 0
        public const uint SendArbitrationReserved26 = 1u << 26;     // to be 1 (specification update, clarification 3)

        public const ulong ReceiveChecksum = 0x5000;
        public const uint ReceiveChecksumAll = 1u << 8 | 1u << 9;
        public const ulong ReceiveFilter = 0x5008;
        public const uint ReceiveFilterExtended = 1u << 15;
        public const ulong AddressLow = 0x5400;
        public const ulong AddressHigh = 0x5404;
        public const uint AddressValid = 1u << 31;

        public const ulong ExpressControl = 0x5B00;
        public const uint ExpressReserved22 = 1u << 22;             // to be 1
        public const ulong ExpressControl2 = 0x5B64;
        public const uint ExpressCompletions = 1u << 0;             // against completions that go wrong

        public const ulong LeastBytes = 0x5B68;

        // A descriptor for sending: an address, then the length with the command, then what else is to be done.
        public const uint SendContext = 1u << 29;
        public const uint SendContextTcp = 1u << 24;
        public const uint SendFrame = 1u << 29 | 1u << 27 | 1u << 25 | 1u << 24 | 1u << 20;    // whole, with its CRC, reported once sent
        public const uint SendDone = 1u << 0;
        public const uint SendInsertChecksum = 1u << 9;

        // One for receiving, as the card writes it back: its third word, with the length in the fourth.
        public const uint ReceivedDone = 1u << 0;
        public const uint ReceivedWhole = 1u << 1;
        public const uint ReceivedUnchecked = 1u << 2;
        public const uint ReceivedChecked = 1u << 4 | 1u << 5;
        public const uint ReceivedBadChecksum = 1u << 29 | 1u << 30;
        public const uint ReceivedDamaged = 0x9700_0000;
    }
}
