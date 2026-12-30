#nullable enable
using System;
using System.Runtime.Intrinsics;

namespace DotOS.DisplaySubsystem
{
    /// <summary>Lays pixels over others (#100), four at a time where the machine can, and with the same result one by one.</summary>
    internal static class PixelRow
    {
        private const uint NoAlpha = 0x01000000;            // a pixel below this has none

        /// <param name="top">Their colours are multiplied by their alpha. As many as there are in <paramref name="below"/>.</param>
        /// <param name="below">Has the result, too.</param>
        public static void Over(ReadOnlySpan<uint> top, Span<uint> below)
        {
            var done = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; done <= below.Length - Vector128<uint>.Count; done += Vector128<uint>.Count)
                {
                    var above = Vector128.Create(top.Slice(done, Vector128<uint>.Count));
                    var alpha = above >>> 24;
                    var target = below.Slice(done, Vector128<uint>.Count);
                    if (alpha == Vector128.Create(255u))
                        above.CopyTo(target);
                    else if (alpha != Vector128<uint>.Zero)
                        Over(above, alpha, Vector128.Create((ReadOnlySpan<uint>)target)).CopyTo(target);
                }
            }

            for (; done < below.Length; done++)
                below[done] = Over(top[done], below[done]);
        }

        /// <summary>A pixel whose colours are multiplied by its alpha, over another.</summary>
        internal static uint Over(uint top, uint below)
        {
            var alpha = top >> 24;
            if (alpha == 255)
                return top;
            if (alpha == 0)
                return below;
            // Two channels at a time. x * a / 255, rounded, is (x * a + 128 + (x * a + 128 >> 8)) >> 8.
            var rest = 255 - alpha;
            var even = (below & 0x00FF00FF) * rest + 0x00800080;
            even = (even + ((even >> 8) & 0x00FF00FF)) >> 8 & 0x00FF00FF;
            var odd = (below >> 8 & 0x00FF00FF) * rest + 0x00800080;
            odd = odd + ((odd >> 8) & 0x00FF00FF) & 0xFF00FF00;
            return Added(top & 0x00FF00FF, even) | Added(top >> 8 & 0x00FF00FF, odd >> 8) << 8;
        }

        // The same for four pixels, a channel in each 16 bits.
        private static Vector128<uint> Over(Vector128<uint> top, Vector128<uint> alpha, Vector128<uint> below)
        {
            var rest = (~(alpha * Vector128.Create(0x01010101u))).AsByte();
            var half = Vector128.Create((ushort)128);
            var lower = Vector128.WidenLower(below.AsByte()) * Vector128.WidenLower(rest) + half;
            var upper = Vector128.WidenUpper(below.AsByte()) * Vector128.WidenUpper(rest) + half;
            var left = Vector128.Narrow((lower + (lower >>> 8)) >>> 8, (upper + (upper >>> 8)) >>> 8);
            // What has no alpha has no colour, whatever it says.
            var sum = left + (top & ~Vector128.LessThan(top, Vector128.Create(NoAlpha))).AsByte();
            return (sum | Vector128.LessThan(sum, left)).AsUInt32();
        }

        // An app can say that a colour is more than its alpha: such a one is as bright as it gets, and does not run into the next.
        private static uint Added(uint a, uint b)
        {
            var sum = a + b;
            var over = sum & 0x01000100;
            return (sum | over - (over >> 8)) & 0x00FF00FF;
        }
    }
}
