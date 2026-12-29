using System;

namespace DotKernel.Interfaces
{
    /// <summary>With whom an app may talk over the network (#91), in either direction.</summary>
    [Flags]
    public enum AppAccess : byte
    {
        None = 0,

        /// <summary>Other programs on this machine.</summary>
        Machine = 1 << 0,

        /// <summary>The local network: the devices at home, the router among them.</summary>
        Local = 1 << 1,

        /// <summary>Everything else, and the names of machines.</summary>
        Internet = 1 << 2,

        /// <summary>Those can also begin, at the ports that the manifest names.</summary>
        Listen = 1 << 3,
    }

    /// <summary>What the owner decided about an app and the network (#91).</summary>
    public enum NetworkDecision : byte
    {
        /// <summary>Nothing: it has what its manifest says, but was not allowed to listen to others.</summary>
        None = 0,

        /// <summary>It may listen, too.</summary>
        MayListen = 1,

        /// <summary>It may not listen.</summary>
        MayNotListen = 2,

        /// <summary>It gets no network at all.</summary>
        Blocked = 3,
    }

    /// <summary>The ports of a manifest's <c>listen</c> on their way to the Network subsystem.</summary>
    public static class ListenPorts
    {
        public const int Most = 8;

        /// <summary>For each the protocol, 6 for TCP or 17 for UDP, and the port, its high byte first.</summary>
        public const int EntryBytes = 3;

        public const byte Tcp = 6;
        public const byte Udp = 17;

        public static bool Has(byte[] ports, byte protocol, ushort port)
        {
            for (var i = 0; i + EntryBytes <= ports.Length; i += EntryBytes)
            {
                if (ports[i] == protocol && ports[i + 1] == port >> 8 && ports[i + 2] == (byte)port)
                    return true;
            }

            return false;
        }
    }
}
