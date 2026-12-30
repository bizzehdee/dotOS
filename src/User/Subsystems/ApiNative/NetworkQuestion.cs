#nullable enable
using DotOS.Interfaces;

namespace DotOS.ApiNative
{
    /// <summary>What the owner is asked about listening (#91). Pure: tested on the host.</summary>
    internal static class NetworkQuestion
    {
        /// <summary>Between programs of one machine the manifest is enough.</summary>
        public static bool IsNeeded(AppManifest manifest) => manifest.Ports.Length != 0 && (manifest.Network & (AppAccess.Local | AppAccess.Internet)) != 0;

        public static string For(string app, AppManifest manifest)
        {
            var isLocal = (manifest.Network & AppAccess.Local) != 0;
            var isInternet = (manifest.Network & AppAccess.Internet) != 0;
            var who = isLocal && isInternet ? "the local network and the internet" : isLocal ? "the local network" : "the internet";
            return "May machines on " + who + " connect to the app " + app + ", at " + manifest.PortsText + "?";
        }
    }
}
