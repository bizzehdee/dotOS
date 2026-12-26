#nullable enable

using System;
using System.Runtime.CompilerServices;

namespace DotKernel.Crypto
{
    /// <summary>For comparing with a secret, such as a tag: how long it takes must not tell how much was right.</summary>
    public static class ConstantTime
    {
        /// <summary>Looks at every byte, whatever the first ones are. Only different lengths are told apart at once.</summary>
        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public static bool AreEqual(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        {
            if (left.Length != right.Length)
                return false;
            var difference = 0;
            for (var i = 0; i < left.Length; i++)
                difference |= left[i] ^ right[i];
            return difference == 0;
        }
    }
}
