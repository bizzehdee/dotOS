#nullable enable
namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>What the 16-byte entries of every ring are (#81; xHCI 1.2c §6.4.6).</summary>
    internal enum TrbType : uint
    {
        Normal = 1,
        SetupStage = 2,
        DataStage = 3,
        StatusStage = 4,
        Link = 6,
        EnableSlot = 9,
        DisableSlot = 10,
        AddressDevice = 11,
        ConfigureEndpoint = 12,
        EvaluateContext = 13,
        ResetEndpoint = 14,
        StopEndpoint = 15,
        SetDequeuePointer = 16,
        TransferEvent = 32,
        CommandCompletion = 33,
        PortStatusChange = 34,
        HostControllerEvent = 37,
    }

    /// <summary>How a command or a transfer ended (§6.4.5): those that this driver tells apart.</summary>
    internal enum CompletionCode : uint
    {
        None = 0,
        Success = 1,
        Stall = 6,
        SlotNotEnabled = 11,
        ShortPacket = 13,
        Stopped = 26,
        StoppedInvalidLength = 27,
        StoppedShortPacket = 28,
    }

    /// <summary>An entry as the controller wrote it: nothing in it is trusted.</summary>
    internal readonly struct Trb
    {
        public const int Bytes = 16;
        public const uint CycleBit = 1;

        private const int TypeShift = 10;

        public readonly ulong Parameter;
        public readonly uint Status;
        public readonly uint Control;

        public Trb(ulong parameter, uint status, uint control)
        {
            Parameter = parameter;
            Status = status;
            Control = control;
        }

        public TrbType Type => (TrbType)(Control >> TypeShift & 0x3F);

        /// <summary>Of an event.</summary>
        public CompletionCode Code => (CompletionCode)(Status >> 24);

        /// <summary>Of a transfer's event: the bytes that were not moved.</summary>
        public uint Left => Status & 0xFF_FFFF;

        public uint Slot => Control >> 24;

        /// <summary>Of a transfer's event: the endpoint's place in the device's context.</summary>
        public uint Endpoint => Control >> 16 & 0x1F;

        /// <summary>Of a port's event.</summary>
        public uint Port => (uint)Parameter >> 24;

        public static uint ControlOf(TrbType type) => (uint)type << TypeShift;
    }
}
