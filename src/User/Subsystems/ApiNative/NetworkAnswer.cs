#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.ApiNative
{
    /// <summary>
    /// The owner's decision about an app and the network as it stands in Config (#91). An answer about listening names the networks and ports that it was
    /// about, and counts for no others. Pure: tested on the host.
    /// </summary>
    internal static class NetworkAnswer
    {
        public const string Blocked = "blocked";

        private const string Yes = "may listen: ";
        private const string No = "may not listen: ";

        public static string For(bool yes, AppManifest manifest) => (yes ? Yes : No) + manifest.NetworkText;

        public static NetworkDecision Read(string stored, AppManifest manifest)
        {
            if (stored.Length == 0)
                return NetworkDecision.None;
            if (stored.StartsWith(Yes))
                return stored == For(true, manifest) ? NetworkDecision.MayListen : NetworkDecision.None;
            if (stored.StartsWith(No))
                return stored == For(false, manifest) ? NetworkDecision.MayNotListen : NetworkDecision.None;
            // Also what nobody can have written.
            return NetworkDecision.Blocked;
        }

        /// <summary>What the app gets now. Between programs of one machine the manifest is enough to listen.</summary>
        public static AppAccess Access(AppManifest manifest, NetworkDecision decision)
        {
            if (decision == NetworkDecision.Blocked)
                return AppAccess.None;
            var mayListen = manifest.Ports.Length != 0 && (!NeedsAnswer(manifest) || decision == NetworkDecision.MayListen);
            return manifest.Network | (mayListen ? AppAccess.Listen : AppAccess.None);
        }

        public static bool NeedsAnswer(AppManifest manifest) => manifest.Ports.Length != 0 && (manifest.Network & (AppAccess.Local | AppAccess.Internet)) != 0;

        public static string Question(string app, AppManifest manifest)
        {
            var isLocal = (manifest.Network & AppAccess.Local) != 0;
            var isInternet = (manifest.Network & AppAccess.Internet) != 0;
            var who = isLocal && isInternet ? "the local network and the internet" : isLocal ? "the local network" : "the internet";
            return "May machines on " + who + " connect to the app " + app + ", at " + manifest.PortsText + "?";
        }
    }
}
