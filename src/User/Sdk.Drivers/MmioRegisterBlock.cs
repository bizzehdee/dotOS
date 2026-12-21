using DotKernel.Abi;
using DotKernel.Hardware;

namespace DotKernel.Drivers
{
    /// <summary>
    /// Memory-mapped registers (#53): an <see cref="MmioRegion"/> mapped into the driver, uncached (or write-combining).
    /// Closing it gives the capability up, which unmaps it.
    /// </summary>
    public sealed class MmioRegisterBlock : RegisterBlock
    {
        private readonly RegisterWindow _window;

        private MmioRegisterBlock(RegisterWindow window) => _window = window;

        /// <summary>Maps <paramref name="region"/>; the block owns the capability from then on.</summary>
        public static Status Map(MmioRegion region, out MmioRegisterBlock block, bool writeCombining = false)
        {
            var window = RegisterWindow.Map(region, writeCombining, out var status);
            block = window == null ? null : new MmioRegisterBlock(window);
            return status;
        }

        public override ulong Length => _window.Length;

        public override bool IsGone => _window.IsGone;

        public override byte Read8(ulong offset) => _window.Read8(offset);

        public override ushort Read16(ulong offset) => _window.Read16(offset);

        public override uint Read32(ulong offset) => _window.Read32(offset);

        public override ulong Read64(ulong offset) => _window.Read64(offset);

        public override void Write8(ulong offset, byte value) => _window.Write8(offset, value);

        public override void Write16(ulong offset, ushort value) => _window.Write16(offset, value);

        public override void Write32(ulong offset, uint value) => _window.Write32(offset, value);

        public override void Write64(ulong offset, ulong value) => _window.Write64(offset, value);

        public void Close() => _window.Close();
    }
}
