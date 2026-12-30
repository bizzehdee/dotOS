#nullable enable
using DotOS.Api;
using DotOS.Interfaces;

namespace DotOS.Apps
{
    /// <summary>What part of the network a host is likely in (#223), so that the owner is asked about that and no more. The Network subsystem decides what it is in. Pure: tested on the host.</summary>
    internal static class HostReach
    {
        public static AppAccess Of(string host)
        {
            if (host == "localhost" || host.EndsWith(".localhost"))
                return AppAccess.Machine;
            if (!NetworkAddress.TryParse(host, out var address))
                return AppAccess.Internet;                      // names need it
            return address.IsV4 ? OfV4((uint)address.Low) : OfV6(address.High, address.Low);
        }

        // RFC 1122, RFC 1918 and RFC 3927.
        private static AppAccess OfV4(uint address) => address >> 24 == 127 ? AppAccess.Machine
            : address >> 24 == 10 || address >> 20 == 0xAC1 || address >> 16 is 0xC0A8 or 0xA9FE ? AppAccess.Local
            : AppAccess.Internet;

        // RFC 4291 (::1 and fe80::/10) and RFC 4193 (fc00::/7).
        private static AppAccess OfV6(ulong high, ulong low) => high == 0 && low == 1 ? AppAccess.Machine
            : high >> 54 == 0x3FA || high >> 57 == 0x7E ? AppAccess.Local
            : AppAccess.Internet;
    }
}
