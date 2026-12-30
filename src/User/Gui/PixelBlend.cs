using System;
using System.Runtime.Intrinsics;

namespace DotOS.Gui
{
    /// <summary>
    /// Blends colours into a row of 0xRRGGBB (#100), four pixels at a time where the machine can, and with the same result one by one. Colours are 0xAARRGGBB and not multiplied by
    /// their alpha.
    /// </summary>
    internal static class PixelBlend
    {
        private const uint Colours = 0xFFFFFF;
        private const uint EachByte = 0x01010101;

        /// <summary>One colour over all of them.</summary>
        public static void Fill(Span<uint> row, uint colour)
        {
            var alpha = colour >> 24;
            var done = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                var above = Vector128.Create(colour);
                var alphas = Vector128.Create(alpha * EachByte);
                for (; done <= row.Length - Vector128<uint>.Count; done += Vector128<uint>.Count)
                    Mix(row.Slice(done, Vector128<uint>.Count), above, alphas);
            }

            for (; done < row.Length; done++)
                row[done] = Blend(row[done], colour, alpha);
        }

        /// <summary>Each with its own colour and alpha.</summary>
        public static void Draw(Span<uint> row, ReadOnlySpan<uint> colours)
        {
            var done = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; done <= row.Length - Vector128<uint>.Count; done += Vector128<uint>.Count)
                {
                    var above = Vector128.Create(colours.Slice(done, Vector128<uint>.Count));
                    Mix(row.Slice(done, Vector128<uint>.Count), above, (above >>> 24) * Vector128.Create(EachByte));
                }
            }

            for (; done < row.Length; done++)
                row[done] = Blend(row[done], colours[done], colours[done] >> 24);
        }

        /// <summary>One colour, as far as each pixel is covered: a row of a letter.</summary>
        public static void Cover(Span<uint> row, ReadOnlySpan<byte> coverage, uint colour)
        {
            var alpha = colour >> 24;
            var done = 0;
            if (Vector128.IsHardwareAccelerated && alpha == 0xFF)
            {
                var above = Vector128.Create(colour);
                for (; done <= row.Length - Vector128<uint>.Count; done += Vector128<uint>.Count)
                {
                    var four = coverage.Slice(done, Vector128<uint>.Count);
                    if ((four[0] | four[1] | four[2] | four[3]) != 0)
                        Mix(row.Slice(done, Vector128<uint>.Count), above, Vector128.Create(four[0] * EachByte, four[1] * EachByte, four[2] * EachByte, four[3] * EachByte));
                }
            }

            for (; done < row.Length; done++)
            {
                uint covered = coverage[done];
                if (covered != 0)
                    row[done] = Blend(row[done], colour, alpha == 0xFF ? covered : Mix(0, covered, alpha));
            }
        }

        public static uint Blend(uint below, uint colour, uint alpha)
        {
            if (alpha == 0xFF)
                return colour & Colours;
            if (alpha == 0)
                return below;
            return Mix(below >> 16 & 0xFF, colour >> 16 & 0xFF, alpha) << 16 | Mix(below >> 8 & 0xFF, colour >> 8 & 0xFF, alpha) << 8 | Mix(below & 0xFF, colour & 0xFF, alpha);
        }

        // Rounded division by 255, right for all that can come.
        private static uint Mix(uint below, uint above, uint alpha)
        {
            var sum = (above * alpha) + (below * (0xFF - alpha)) + 128;
            return (sum + (sum >> 8)) >> 8;
        }

        // The same for four pixels, a channel in each 16 bits. The alpha of each is in all of its bytes.
        private static void Mix(Span<uint> four, Vector128<uint> above, Vector128<uint> alpha)
        {
            var below = Vector128.Create((ReadOnlySpan<uint>)four).AsByte();
            var part = alpha.AsByte();
            var rest = ~part;
            var half = Vector128.Create((ushort)128);
            var lower = (Vector128.WidenLower(above.AsByte()) * Vector128.WidenLower(part)) + (Vector128.WidenLower(below) * Vector128.WidenLower(rest)) + half;
            var upper = (Vector128.WidenUpper(above.AsByte()) * Vector128.WidenUpper(part)) + (Vector128.WidenUpper(below) * Vector128.WidenUpper(rest)) + half;
            var mixed = Vector128.Narrow((lower + (lower >>> 8)) >>> 8, (upper + (upper >>> 8)) >>> 8).AsUInt32();
            (mixed & Vector128.Create(Colours)).CopyTo(four);
        }
    }
}
