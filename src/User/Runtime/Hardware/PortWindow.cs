using DotKernel.Abi;
using DotKernel.Core.Rt;
using DotKernel.User.Runtime;

namespace DotKernel.Hardware
{
    /// <summary>
    /// An <see cref="IoPortRange"/> opened to this process (#53): 8, 16 and 32-bit port accesses at offsets from its first
    /// port, each checked against the range. A port outside it, or a 64-bit access, is a driver's bug and ends the
    /// process. Closing gives up the capability, which closes the ports on every CPU (#54). x86 only: elsewhere
    /// <see cref="Open"/> gives <see cref="Status.NotImplemented"/>.
    /// </summary>
    public sealed class PortWindow
    {
        private readonly IoPortRange _range;
        private readonly ushort _first;

        private PortWindow(IoPortRange range, ushort first, uint count)
        {
            _range = range;
            _first = first;
            Length = count;
        }

        /// <summary>How many ports it holds.</summary>
        public uint Length { get; }

        public static PortWindow Open(IoPortRange range, out Status status)
        {
            if (!range.TryDescribe(out var first, out var count))
            {
                status = Status.WrongType;
                return null;
            }

            status = range.Open();
            return status == Status.Ok ? new PortWindow(range, first, count) : null;
        }

        public bool IsGone => !_range.TryDescribe(out _, out _);

        public byte Read8(ulong offset) => Ports.ReadByte(Port(offset, 1));

        public ushort Read16(ulong offset) => Ports.ReadUInt16(Port(offset, 2));

        public uint Read32(ulong offset) => Ports.ReadUInt32(Port(offset, 4));

        public void Write8(ulong offset, byte value) => Ports.WriteByte(Port(offset, 1), value);

        public void Write16(ulong offset, ushort value) => Ports.WriteUInt16(Port(offset, 2), value);

        public void Write32(ulong offset, uint value) => Ports.WriteUInt32(Port(offset, 4), value);

        /// <summary>Ends the process: ports have no 64-bit width.</summary>
        public void NoWideAccess() => RuntimeFailure.Now("an I/O port has no 64-bit width");

        public void Close() => _range.Close();

        private ushort Port(ulong offset, uint width)
        {
            if (offset >= Length || width > Length - offset)
                RuntimeFailure.Now("a port outside its range");
            return (ushort)(_first + offset);
        }
    }
}
