#nullable enable
using System;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>How a framebuffer has its pixels (#94): what a row of ours becomes in it. Pure: tested on the host.</summary>
    internal sealed class PixelFormat
    {
        private readonly byte _redSize;
        private readonly byte _redShift;
        private readonly byte _greenSize;
        private readonly byte _greenShift;
        private readonly byte _blueSize;
        private readonly byte _blueShift;

        private PixelFormat(int bytesPerPixel, byte redSize, byte redShift, byte greenSize, byte greenShift, byte blueSize, byte blueShift)
        {
            BytesPerPixel = bytesPerPixel;
            _redSize = redSize;
            _redShift = redShift;
            _greenSize = greenSize;
            _greenShift = greenShift;
            _blueSize = blueSize;
            _blueShift = blueShift;
            IsOurs = bytesPerPixel == 4 && redSize == 8 && greenSize == 8 && blueSize == 8 && redShift == 16 && greenShift == 8 && blueShift == 0;
        }

        public int BytesPerPixel { get; }

        /// <summary>The same as ours, so that nothing has to be converted.</summary>
        public bool IsOurs { get; }

        /// <summary>Null when it is none that can be written.</summary>
        public static PixelFormat? Create(uint bitsPerPixel, byte redSize, byte redShift, byte greenSize, byte greenShift, byte blueSize, byte blueShift) =>
            bitsPerPixel is 16 or 24 or 32 && Fits(redSize, redShift, bitsPerPixel) && Fits(greenSize, greenShift, bitsPerPixel) && Fits(blueSize, blueShift, bitsPerPixel)
                ? new PixelFormat((int)bitsPerPixel / 8, redSize, redShift, greenSize, greenShift, blueSize, blueShift) : null;

        /// <summary>0xRRGGBB, each colour cut to its size.</summary>
        public uint Pack(uint rgb) => Channel(rgb >> 16, _redSize, _redShift) | Channel(rgb >> 8, _greenSize, _greenShift) | Channel(rgb, _blueSize, _blueShift);

        /// <summary>A row of ours in this format, the lowest byte first, as memory has it on every machine this runs on.</summary>
        public void Convert(ReadOnlySpan<uint> pixels, Span<byte> into)
        {
            var at = 0;
            foreach (var each in pixels)
            {
                var value = Pack(each);
                for (var i = 0; i < BytesPerPixel; i++, value >>= 8)
                    into[at++] = (byte)value;
            }
        }

        private static uint Channel(uint value, byte size, byte shift) => size == 0 ? 0 : ((value & 0xFF) >> (8 - size)) << shift;

        private static bool Fits(byte size, byte shift, uint bits) => size <= 8 && shift + size <= bits;
    }
}
