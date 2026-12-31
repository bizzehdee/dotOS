#nullable enable
namespace DotOS.Drivers.Usb
{
    /// <summary>
    /// Which USB device something is meant for (#134), as a number: its maker, its product and the ports on the way to it. The product alone could also be
    /// that of an adapter that somebody plugs in.
    /// </summary>
    internal static class UsbPlace
    {
        private const int DigitBits = 4;
        private const int IdentityDigits = 4;
        private const uint MostPorts = 7;               // a controller's own port and those of five hubs, with room to spare
        private const uint MostPort = 15;

        /// <param name="ports">From the controller's own, each behind a dot, as in <c>1.1.3</c>.</param>
        /// <param name="vendor">In hexadecimal.</param>
        /// <param name="product">In hexadecimal.</param>
        /// <returns>0 when it is none, or one that this cannot say.</returns>
        public static ulong Of(string ports, string vendor, string product)
        {
            if (!TryHex(vendor, out var maker) || !TryHex(product, out var kind))
                return 0;
            uint route = 0;
            uint count = 0;
            uint port = 0;
            for (var i = 0; i <= ports.Length; i++)
            {
                if (i < ports.Length && ports[i] is >= '0' and <= '9')
                {
                    port = (port * 10) + ports[i] - '0';
                    if (port > MostPort)
                        return 0;
                    continue;
                }

                if (port == 0 || ++count > MostPorts || (i < ports.Length && ports[i] != '.'))
                    return 0;
                route = route << DigitBits | port;
                port = 0;
            }

            return (ulong)route << 32 | maker << 16 | kind;
        }

        private static bool TryHex(string text, out uint value)
        {
            value = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var digit = text[i] switch
                {
                    >= '0' and <= '9' => text[i] - '0',
                    >= 'a' and <= 'f' => text[i] - 'a' + 10,
                    >= 'A' and <= 'F' => text[i] - 'A' + 10,
                    _ => -1,
                };
                if (digit < 0)
                    return false;
                value = value << DigitBits | (uint)digit;
            }

            return text.Length is > 0 and <= IdentityDigits;
        }
    }
}
