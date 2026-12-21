#nullable enable
namespace DotKernel.Drivers.BootFramebuffer
{
    /// <summary>
    /// The boot framebuffer as the kernel describes it (#55; 56 bytes little-endian, from Limine's framebuffer response):
    /// magic <c>DKFB1</c>, physical base, width, height, pitch, bits per pixel, memory model, and each colour's mask
    /// size and shift. <see cref="TryParse"/> accepts only what can be drawn safely inside the region Device carved.
    /// </summary>
    internal sealed class FramebufferFormat
    {
        public const int DescriptionBytes = 56;
        private const ulong Magic = 0x0000_0031_4246_4B44;     // "DKFB1"
        private const byte RgbModel = 1;
        private const uint MaxDimension = 16384;

        public ulong Base { get; private set; }

        public uint Width { get; private set; }

        public uint Height { get; private set; }

        public uint Pitch { get; private set; }

        public uint BitsPerPixel { get; private set; }

        public uint BytesPerPixel => BitsPerPixel / 8;

        public byte RedSize { get; private set; }

        public byte RedShift { get; private set; }

        public byte GreenSize { get; private set; }

        public byte GreenShift { get; private set; }

        public byte BlueSize { get; private set; }

        public byte BlueShift { get; private set; }

        /// <summary>
        /// Parses and checks <paramref name="description"/> against the region it must lie in (<paramref name="regionBase"/>,
        /// <paramref name="regionBytes"/>); <paramref name="problem"/> names the first rule broken.
        /// </summary>
        public static bool TryParse(byte[]? description, ulong regionBase, ulong regionBytes, out FramebufferFormat? format, out string problem)
        {
            format = null;
            problem = string.Empty;
            if (description == null || description.Length < DescriptionBytes || U64(description, 0) != Magic)
                return Fail("no framebuffer description", out problem);
            var parsed = new FramebufferFormat { Base = U64(description, 8) };
            var width = U64(description, 16);
            var height = U64(description, 24);
            var pitch = U64(description, 32);
            parsed.BitsPerPixel = (uint)(description[40] | description[41] << 8);
            var model = description[42];
            parsed.RedSize = description[43];
            parsed.RedShift = description[44];
            parsed.GreenSize = description[45];
            parsed.GreenShift = description[46];
            parsed.BlueSize = description[47];
            parsed.BlueShift = description[48];
            if (model != RgbModel)
                return Fail("memory model " + model + " is not RGB", out problem);
            if (parsed.BitsPerPixel != 16 && parsed.BitsPerPixel != 24 && parsed.BitsPerPixel != 32)
                return Fail(parsed.BitsPerPixel + " bits per pixel is not supported", out problem);
            if (width == 0 || height == 0 || width > MaxDimension || height > MaxDimension)
                return Fail("a size of " + width + "x" + height + " is not plausible", out problem);
            if (pitch < width * parsed.BytesPerPixel || pitch > MaxDimension * 4)
                return Fail("a pitch of " + pitch + " does not fit a row", out problem);
            if (!Mask(parsed.RedSize, parsed.RedShift, parsed.BitsPerPixel) || !Mask(parsed.GreenSize, parsed.GreenShift, parsed.BitsPerPixel)
                || !Mask(parsed.BlueSize, parsed.BlueShift, parsed.BitsPerPixel))
                return Fail("a colour mask lies outside the pixel", out problem);
            if (parsed.Base != regionBase || pitch * height > regionBytes)
                return Fail("it does not lie inside the carved region", out problem);
            parsed.Width = (uint)width;
            parsed.Height = (uint)height;
            parsed.Pitch = (uint)pitch;
            format = parsed;
            return true;
        }

        /// <summary>0xRRGGBB packed into this framebuffer's pixel, each channel cut to its mask's size.</summary>
        public uint Pack(uint rgb) =>
            Channel(rgb >> 16, RedSize, RedShift) | Channel(rgb >> 8, GreenSize, GreenShift) | Channel(rgb, BlueSize, BlueShift);

        private static uint Channel(uint value, byte size, byte shift) => size == 0 ? 0 : ((value & 0xFF) >> (8 - size)) << shift;

        private static bool Mask(byte size, byte shift, uint bits) => size <= 8 && shift + size <= bits;

        private static bool Fail(string text, out string problem)
        {
            problem = text;
            return false;
        }

        private static ulong U64(byte[] bytes, int at)
        {
            ulong value = 0;
            for (var i = 7; i >= 0; i--)
                value = value << 8 | bytes[at + i];
            return value;
        }
    }
}
