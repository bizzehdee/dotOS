#nullable enable
namespace DotOS.Drivers.Usb.Host
{
    /// <summary>The 8 bytes of a control request (#82; USB 2.0 §9.3), and who may make which.</summary>
    internal static class UsbRequest
    {
        public const byte FromDevice = 0x80;
        public const byte ToHubPort = 0x23;
        public const byte ToEndpoint = 0x02;

        public const byte GetStatus = 0;
        public const byte ClearFeature = 1;
        public const byte SetAddress = 5;
        public const byte GetDescriptor = 6;
        public const byte GetConfiguration = 8;
        public const byte SetConfiguration = 9;
        public const byte GetInterface = 10;
        public const byte SetInterface = 11;
        public const byte ClearTtBuffer = 8;

        public const uint EndpointHalt = 0;
        public const uint PortEnable = 1;

        private const byte ToInterface = 0x01;

        private const int Standard = 0;
        private const int Reserved = 3;
        private const int Device = 0;
        private const int Interface = 1;
        private const int Endpoint = 2;
        private const int Other = 3;

        public static ulong Of(byte type, byte request, uint value, uint index, int bytes) =>
            type | (ulong)request << 8 | (ulong)(value & 0xFFFF) << 16 | (ulong)(index & 0xFFFF) << 32 | (ulong)bytes << 48;

        public static bool IsIn(ulong setup) => (setup & FromDevice) != 0;

        public static int Bytes(ulong setup) => (int)(setup >> 48);

        /// <summary>
        /// Whether the driver of <paramref name="own"/> may make it. How the device is set up stays the bus's: no other request may
        /// change that, but for the setting of an interface for data that moves none in its first: the driver turns it on and off. What concerns the whole device is its driver's only when it has <paramref name="isOnly"/> this interface.
        /// </summary>
        public static bool IsAllowed(ulong setup, UsbInterface own, bool isOnly)
        {
            var kind = (int)(setup >> 5) & 3;
            var recipient = (int)setup & 0x1F;
            var request = (byte)(setup >> 8);
            var index = (byte)(setup >> 32);
            if (kind == Reserved)
                return false;
            if (kind == Standard)
            {
                if (!IsIn(setup))
                    return IsForSetting(setup, own);
                return recipient switch
                {
                    Device => request is GetStatus or GetDescriptor or GetConfiguration,
                    Interface => own.Part(index) != null && request is GetStatus or GetDescriptor or GetInterface,
                    Endpoint => HasEndpoint(own, index) && request == GetStatus,
                    _ => false,
                };
            }

            return recipient switch
            {
                Device or Other => isOnly,
                Interface => own.Part(index) != null,
                Endpoint => HasEndpoint(own, index),
                _ => false,
            };
        }

        private static bool IsForSetting(ulong setup, UsbInterface own)
        {
            var value = (ushort)(setup >> 16);
            var part = (byte)setup == ToInterface && (byte)(setup >> 8) == SetInterface && Bytes(setup) == 0 ? own.Part((byte)(setup >> 32)) : null;
            return part != null && part.Setting != 0 && (value == 0 || value == part.Setting);
        }

        private static bool HasEndpoint(UsbInterface own, byte address) => own.Endpoints.Exists(each => each.Address == address);
    }
}
