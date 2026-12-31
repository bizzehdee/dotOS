#nullable enable
using DotOS.Abi;
using DotOS.Drivers.Usb;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>A chip's registers, of 32 bits each, which it is asked for by USB requests (#134). A wait always has an end.</summary>
    internal sealed class ChipRegisters
    {
        private const byte ToMaker = 0x40;
        private const byte FromMaker = 0xC0;
        private const byte WriteRequest = 0xA0;
        private const byte ReadRequest = 0xA1;
        private const int Bytes = 4;
        private const int WaitMilliseconds = 1_000;
        private const int PauseMilliseconds = 2;

        private readonly UsbLink _link;

        public ChipRegisters(UsbLink link) => _link = link;

        public Status Read(uint register, out uint value)
        {
            value = 0;
            var status = _link.Read(FromMaker, ReadRequest, 0, register, Bytes, out var said);
            if (status != Status.Ok)
                return status;
            if (said.Length != Bytes)
                return Status.DeviceError;
            value = FrameReader.Read32(said, 0);
            return Status.Ok;
        }

        public Status Write(uint register, uint value) =>
            _link.Send(ToMaker, WriteRequest, 0, register, new byte[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24) });

        /// <summary>Takes bits away and then adds some; the others stay.</summary>
        public Status Change(uint register, uint without, uint with)
        {
            var status = Read(register, out var value);
            return status == Status.Ok ? Write(register, (value & ~without) | with) : status;
        }

        /// <summary>Until of the bits in <paramref name="mask"/> exactly <paramref name="wanted"/> are set.</summary>
        public Status Await(uint register, uint mask, uint wanted, out uint value)
        {
            var end = _link.Milliseconds + WaitMilliseconds;
            while (true)
            {
                var isLast = _link.Milliseconds >= end;
                var status = Read(register, out value);
                if (status != Status.Ok || (value & mask) == wanted)
                    return status;
                if (isLast)
                    return Status.TimedOut;
                status = _link.Pause(PauseMilliseconds);
                if (status != Status.Ok)
                    return status;
            }
        }
    }
}
