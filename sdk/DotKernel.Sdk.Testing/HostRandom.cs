using System;
using System.Security.Cryptography;
using DotKernel.Abi;

namespace DotKernel.User.Runtime
{
    /// <summary>The host's random numbers (#93), for <c>DotKernel.Tls</c>.</summary>
    internal static class CurrentProcess
    {
        public static Status RandomNumber(out ulong value)
        {
            Span<byte> bytes = stackalloc byte[8];
            RandomNumberGenerator.Fill(bytes);
            value = BitConverter.ToUInt64(bytes);
            return Status.Ok;
        }
    }
}
