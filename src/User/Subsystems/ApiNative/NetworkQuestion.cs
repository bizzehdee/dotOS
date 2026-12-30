#nullable enable
using DotOS.Interfaces;

namespace DotOS.ApiNative
{
    /// <summary>What the owner is asked before an app gets some of the network (#91, #223). Pure: tested on the host.</summary>
    internal static class NetworkQuestion
    {
        /// <summary>Whether it may talk to those: <paramref name="permission"/> is one of <see cref="AppPermissions.Network"/>.</summary>
        public static string ForReach(string app, AppPermissions permission) => "May the app " + app + " " + PermissionList.TextAt(PermissionList.IndexOf(permission)) + "?";

        /// <summary>Whether others may connect to it, at the ports in its manifest.</summary>
        public static string ForListening(string app, AppManifest manifest)
        {
            var who = string.Empty;
            Add(ref who, manifest, AppAccess.Machine, "this machine");
            Add(ref who, manifest, AppAccess.Local, "the local network");
            Add(ref who, manifest, AppAccess.Internet, "the internet");
            return "May others on " + who + " connect to the app " + app + ", at " + manifest.PortsText + "?";
        }

        private static void Add(ref string who, AppManifest manifest, AppAccess reach, string name)
        {
            if ((manifest.Network & reach) != 0)
                who += (who.Length == 0 ? string.Empty : " or ") + name;
        }
    }
}
