#nullable enable
using System;
using DotKernel.Crypto;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// Where a connection's numbers begin (RFC 6528, RFC 7323 §5.4): a stranger cannot guess them from those of other connections, yet between the
    /// same two ports they only go up, so that nothing of an earlier connection fits into the next.
    /// </summary>
    internal sealed class ConnectionSecret
    {
        private const int SecretBytes = 32;
        private const int InputBytes = (2 * IpAddress.V6Bytes) + 4;
        private const ulong SequenceTickNanoseconds = 4000;

        private readonly StackState _state;
        private readonly byte[] _secret = new byte[SecretBytes];
        private readonly byte[] _input = new byte[InputBytes];

        public ConnectionSecret(StackState state)
        {
            _state = state;
            for (var i = 0; i < SecretBytes; i++)
                _secret[i] = (byte)state.Random();
        }

        /// <param name="timestamps">What is added to the time in milliseconds.</param>
        public void Begin(TcpKey key, out uint sequence, out uint timestamps)
        {
            var input = _input.AsSpan();
            key.Local.WriteV6(input);
            key.Remote.WriteV6(input.Slice(IpAddress.V6Bytes));
            Be.Write16(input.Slice(2 * IpAddress.V6Bytes), key.LocalPort);
            Be.Write16(input.Slice((2 * IpAddress.V6Bytes) + 2), key.RemotePort);
            var tag = HmacSha256.Tag(_secret, _input).AsSpan();
            sequence = Be.Read32(tag) + (uint)(_state.Now / SequenceTickNanoseconds);
            timestamps = Be.Read32(tag.Slice(4));
        }
    }
}
