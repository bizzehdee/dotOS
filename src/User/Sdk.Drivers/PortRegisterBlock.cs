using DotKernel.Abi;
using DotKernel.Hardware;

namespace DotKernel.Drivers
{
    /// <summary>
    /// x86 I/O ports as registers (#53): offset 0 is the range's first port. Opening it opens the ports to the driver for
    /// as long as it holds the capability (#54). Ports have no 64-bit width: such an access ends the process. Other
    /// architectures have no ports: <see cref="Open"/> gives <see cref="Status.NotImplemented"/> there.
    /// </summary>
    public sealed class PortRegisterBlock : RegisterBlock
    {
        private readonly PortWindow _window;

        private PortRegisterBlock(PortWindow window) => _window = window;

        /// <summary>Opens <paramref name="range"/>'s ports; the block owns the capability from then on.</summary>
        public static Status Open(IoPortRange range, out PortRegisterBlock block)
        {
            var window = PortWindow.Open(range, out var status);
            block = window == null ? null : new PortRegisterBlock(window);
            return status;
        }

        public override ulong Length => _window.Length;

        public override bool IsGone => _window.IsGone;

        public override byte Read8(ulong offset) => _window.Read8(offset);

        public override ushort Read16(ulong offset) => _window.Read16(offset);

        public override uint Read32(ulong offset) => _window.Read32(offset);

        public override ulong Read64(ulong offset)
        {
            _window.NoWideAccess();
            return 0;
        }

        public override void Write8(ulong offset, byte value) => _window.Write8(offset, value);

        public override void Write16(ulong offset, ushort value) => _window.Write16(offset, value);

        public override void Write32(ulong offset, uint value) => _window.Write32(offset, value);

        public override void Write64(ulong offset, ulong value) => _window.NoWideAccess();

        /// <summary>Gives the capability up, which closes the ports.</summary>
        public void Close() => _window.Close();
    }
}
