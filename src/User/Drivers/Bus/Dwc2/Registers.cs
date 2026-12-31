#nullable enable
namespace DotOS.Drivers.Usb.Dwc2
{
    /// <summary>The controller's registers in host mode (#132), named as in Linux's drivers/usb/dwc2/hw.h.</summary>
    internal static class Registers
    {
        public const ulong Bytes = 0x1000;                      // without the FIFOs, which DMA fills

        public const ulong BusConfiguration = 0x008;            // GAHBCFG
        public const uint InterruptsOn = 1;
        public const uint WaitForWrites = 1 << 4;               // the BCM2835's own: a transfer ends when its data is in memory
        public const uint UseDma = 1 << 5;

        public const ulong UsbConfiguration = 0x00C;            // GUSBCFG
        public const uint LongestTimeout = 7;
        public const uint WidePhy = 1 << 3;
        public const uint UlpiPhy = 1 << 4;
        public const uint SessionRequest = 1 << 8;
        public const uint HostNegotiation = 1 << 9;
        public const uint UlpiFullSpeed = 1 << 17;
        public const uint UlpiClockSuspend = 1 << 19;
        public const uint UlpiExternalPower = 1 << 20;
        public const uint LinePulse = 1 << 22;
        public const uint ForceHost = 1 << 29;
        public const uint ForceDevice = 1 << 30;

        public const ulong Reset = 0x010;                       // GRSTCTL
        public const uint ResetCore = 1;
        public const uint FlushReceive = 1 << 4;
        public const uint FlushTransmit = 1 << 5;
        public const uint AllTransmit = 0x10 << 6;
        public const uint BusIdle = 1u << 31;

        public const ulong Interrupts = 0x014;                  // GINTSTS
        public const ulong InterruptMask = 0x018;
        public const uint IsHost = 1;
        public const uint StartOfFrame = 1 << 3;
        public const uint PortInterrupt = 1 << 24;
        public const uint ChannelInterrupt = 1 << 25;
        public const uint Disconnected = 1 << 29;

        public const ulong ReceiveFifo = 0x024;
        public const ulong TransmitFifo = 0x028;
        public const ulong PeriodicFifo = 0x100;

        public const ulong Identity = 0x040;                    // GSNPSID
        public const uint IdentityMask = 0xFFFF_0000;
        public const uint DesignWareUsb = 0x4F54_0000;          // "OT"
        public const ulong Hardware2 = 0x048;
        public const ulong Hardware3 = 0x04C;

        public const ulong HostConfiguration = 0x400;           // HCFG
        public const uint ClockAndSpeed = 7;
        public const ulong FrameInterval = 0x404;
        public const ulong FrameNumber = 0x408;
        public const uint FrameMask = 0x3FFF;
        public const ulong ChannelInterrupts = 0x414;           // HAINT
        public const ulong ChannelInterruptMask = 0x418;

        public const ulong Port = 0x440;                        // HPRT0
        public const uint PortConnected = 1;
        public const uint PortConnectionChange = 1 << 1;
        public const uint PortEnabled = 1 << 2;                 // writing it turns the port off
        public const uint PortEnableChange = 1 << 3;
        public const uint PortOverCurrent = 1 << 4;
        public const uint PortOverCurrentChange = 1 << 5;
        public const uint PortReset = 1 << 8;
        public const uint PortPower = 1 << 12;
        public const int PortSpeedShift = 17;
        public const uint PortChanges = PortConnectionChange | PortEnableChange | PortOverCurrentChange;

        public const ulong Clocks = 0xE00;                      // PCGCTL

        // A channel.
        public const ulong Channels = 0x500;
        public const ulong ChannelStride = 0x20;

        public const ulong Character = 0x00;                    // HCCHAR
        public const int EndpointShift = 11;
        public const uint DirectionIn = 1 << 15;
        public const uint LowSpeed = 1 << 17;
        public const int TypeShift = 18;
        public const uint Control = 0;
        public const uint Bulk = 2;
        public const uint Interrupt = 3;
        public const int PacketsAFrameShift = 20;
        public const int AddressShift = 22;
        public const uint OddFrame = 1 << 29;
        public const uint Disable = 1 << 30;
        public const uint Enable = 1u << 31;

        public const ulong Split = 0x04;                        // HCSPLT
        public const int HubShift = 7;
        public const uint WholePacket = 3 << 14;
        public const uint Complete = 1 << 16;
        public const uint IsSplit = 1u << 31;

        public const ulong Happened = 0x08;                     // HCINT
        public const ulong HappenedMask = 0x0C;
        public const uint Finished = 1;
        public const uint Halted = 1 << 1;
        public const uint BusError = 1 << 2;
        public const uint Stalled = 1 << 3;
        public const uint Nak = 1 << 4;
        public const uint Ack = 1 << 5;
        public const uint NotYet = 1 << 6;
        public const uint TransactionError = 1 << 7;
        public const uint Babble = 1 << 8;
        public const uint FrameOverrun = 1 << 9;
        public const uint ToggleError = 1 << 10;
        public const uint AllHappened = 0x3FFF;

        public const ulong Size = 0x10;                         // HCTSIZ
        public const uint BytesMask = 0x7FFFF;
        public const int PacketsShift = 19;
        public const uint PacketsMask = 0x3FF;
        public const int PacketIdShift = 29;
        public const uint Data0 = 0;
        public const uint Data1 = 2;
        public const uint Setup = 3;
        public const uint Ping = 1u << 31;

        public const ulong Address = 0x14;                      // HCDMA
    }
}
