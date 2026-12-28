#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A whole IP packet that arrived for this machine, its header checked.</summary>
    internal ref struct Datagram
    {
        public NetInterface Interface;
        public IpAddress Source;
        public IpAddress Destination;
        public byte Protocol;

        /// <summary>It was for everybody, so no error may be sent about it.</summary>
        public bool IsToMany;

        /// <summary>The card checked the checksum of TCP or UDP.</summary>
        public bool IsChecksumGood;

        /// <summary>With its header, as far as an error about it quotes it.</summary>
        public ReadOnlySpan<byte> Packet;

        public ReadOnlySpan<byte> Data;
    }

    /// <summary>Why a packet did not arrive.</summary>
    internal enum IpFailure
    {
        NetworkUnreachable,
        HostUnreachable,
        ProtocolUnreachable,
        PortUnreachable,
        Prohibited,
        TooBig,
        TimeExceeded,
    }

    /// <summary>What is in IP packets of one protocol number.</summary>
    internal interface ITransport
    {
        void Receive(in Datagram datagram);

        /// <summary>
        /// Somebody says that a packet of this machine did not arrive. Anybody can say so: <paramref name="data"/>, the first bytes behind its
        /// header, at least eight, has to be compared with what was sent.
        /// </summary>
        /// <param name="mtu">With <see cref="IpFailure.TooBig"/>, the most that would have passed; 0 when it was not said.</param>
        void Failed(IpAddress source, IpAddress destination, IpFailure failure, int mtu, ReadOnlySpan<byte> data);
    }
}
