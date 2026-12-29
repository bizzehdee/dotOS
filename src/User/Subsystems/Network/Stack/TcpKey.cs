#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What tells connections apart.</summary>
    internal readonly struct TcpKey : IEquatable<TcpKey>
    {
        public TcpKey(IpAddress local, ushort localPort, IpAddress remote, ushort remotePort)
        {
            Local = local;
            LocalPort = localPort;
            Remote = remote;
            RemotePort = remotePort;
        }

        public IpAddress Local { get; }

        public ushort LocalPort { get; }

        public IpAddress Remote { get; }

        public ushort RemotePort { get; }

        public bool Equals(TcpKey other) => LocalPort == other.LocalPort && RemotePort == other.RemotePort && Local == other.Local && Remote == other.Remote;

        public override bool Equals(object? other) => other is TcpKey key && Equals(key);

        public override int GetHashCode() => (LocalPort << 16 | RemotePort) ^ (int)Remote.Low ^ (int)(Remote.High >> 32);
    }
}
