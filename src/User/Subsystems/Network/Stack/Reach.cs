#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// How far away an address is (#91), for what an app may do: this machine, the local network or the internet. In doubt it is local, so that an app for
    /// the internet does not reach a device at home by an address that only looks like one from outside.
    /// </summary>
    internal static class Reach
    {
        private const ulong Nat64 = 0x0064_FF9B_0000_0000;
        private const ulong Nat64Local = 0x0064_FF9B_0001;  // the first 48 bits, RFC 8215
        private const ulong SixToFour = 0x2002;             // the first 16
        private const int OrganizationScope = 8;            // RFC 7346: all below are inside one network

        /// <returns><see cref="AppAccess.Machine"/>, <see cref="AppAccess.Local"/> or <see cref="AppAccess.Internet"/>.</returns>
        public static AppAccess Of(IpAddress address, NetworkStack stack)
        {
            if (address.IsUnspecified || address.IsLoopback || stack.IsOwn(address))
                return AppAccess.Machine;
            // An IPv4 address that a router takes out counts as what it is.
            if (TryTakeInner(address, out var inner))
                return Of(inner, stack) == AppAccess.Internet ? AppAccess.Internet : AppAccess.Local;
            if (address.IsMulticast ? IsLocalGroup(address) : IsLocalByItself(address))
                return AppAccess.Local;
            var routes = stack.Routes.All;
            for (var i = 0; i < routes.Count; i++)
            {
                var route = routes[i];
                if (route.Gateway == address || (route.Gateway.IsUnspecified && !route.Interface.IsLoopback && route.Prefix.Contains(address)))
                    return AppAccess.Local;
            }

            return AppAccess.Internet;
        }

        private static bool TryTakeInner(IpAddress address, out IpAddress inner)
        {
            inner = default;
            if (address.IsV4)
                return false;
            if ((address.High == Nat64 && address.Low >> 32 == 0) || (address.High == 0 && address.Low >> 32 == 0))
                inner = IpAddress.FromV4((uint)address.Low);
            else if (address.High >> 48 == SixToFour)
                inner = IpAddress.FromV4((uint)(address.High >> 16));
            else
                return false;
            return true;
        }

        private static bool IsLocalByItself(IpAddress address)
        {
            if (!address.IsV4)
                // Also those of a site, which RFC 3879 took back.
                return address.IsLinkLocal || address.IsUniqueLocal || address.High >> 54 == 0x3FB || address.High >> 16 == Nat64Local;
            var v4 = address.V4;
            return v4 >> 24 is 0 or 10                      // RFC 1918, and this network
                || v4 >> 20 == 0xAC1                        // 172.16.0.0/12
                || v4 >> 16 is 0xC0A8 or 0xA9FE             // 192.168.0.0/16, and those that a machine gives itself
                || v4 >> 22 == 0x191                        // 100.64.0.0/10, behind a provider's NAT (RFC 6598)
                || v4 >> 28 == 0xF;                         // reserved, and everybody
        }

        private static bool IsLocalGroup(IpAddress address) => address.IsV4
            ? address.V4 >> 8 == 0xE00000 || address.V4 >> 24 == 0xEF                                // 224.0.0.0/24, 239.0.0.0/8 (RFC 2365)
            : ((address.High >> 48) & 0xF) <= OrganizationScope;
    }
}
