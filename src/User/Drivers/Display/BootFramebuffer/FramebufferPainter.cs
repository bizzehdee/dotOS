using DotKernel.Drivers;

namespace DotKernel.Drivers.BootFramebuffer
{
    /// <summary>Draws into the mapped framebuffer (#55), clipping every call to the screen.</summary>
    internal sealed class FramebufferPainter
    {
        private readonly RegisterBlock _memory;
        private readonly FramebufferFormat _format;

        public FramebufferPainter(RegisterBlock memory, FramebufferFormat format)
        {
            _memory = memory;
            _format = format;
        }

        public void Fill(uint x, uint y, uint width, uint height, uint rgb)
        {
            if (!Clip(x, y, ref width, ref height))
                return;
            var pixel = _format.Pack(rgb);
            for (var row = y; row < y + height; row++)
            {
                var at = (ulong)row * _format.Pitch + (ulong)x * _format.BytesPerPixel;
                for (uint column = 0; column < width; column++, at += _format.BytesPerPixel)
                    Put(at, pixel);
            }
        }

        /// <summary>Pixels of three bytes each (red, green, blue) along row <paramref name="y"/> from <paramref name="x"/>.</summary>
        public void WriteRow(uint x, uint y, byte[] pixels)
        {
            var width = (uint)(pixels.Length / 3);
            uint height = 1;
            if (!Clip(x, y, ref width, ref height))
                return;
            var at = (ulong)y * _format.Pitch + (ulong)x * _format.BytesPerPixel;
            for (var i = 0; i < width; i++, at += _format.BytesPerPixel)
                Put(at, _format.Pack((uint)(pixels[3 * i] << 16 | pixels[3 * i + 1] << 8 | pixels[3 * i + 2])));
        }

        private bool Clip(uint x, uint y, ref uint width, ref uint height)
        {
            if (x >= _format.Width || y >= _format.Height || width == 0 || height == 0)
                return false;
            if (width > _format.Width - x)
                width = _format.Width - x;
            if (height > _format.Height - y)
                height = _format.Height - y;
            return true;
        }

        private void Put(ulong at, uint pixel)
        {
            switch (_format.BytesPerPixel)
            {
                case 4:
                    _memory.Write32(at, pixel);
                    break;
                case 2:
                    _memory.Write16(at, (ushort)pixel);
                    break;
                default:
                    _memory.Write8(at, (byte)pixel);
                    _memory.Write8(at + 1, (byte)(pixel >> 8));
                    _memory.Write8(at + 2, (byte)(pixel >> 16));
                    break;
            }
        }
    }
}
