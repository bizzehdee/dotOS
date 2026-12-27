using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.VolumeTests
{
    /// <summary>A session to a volume (#71). A byte of the host's pattern depends on its place on the disk, so a wrong place shows.</summary>
    internal sealed class Volume
    {
        private const int SectorBytes = 512;
        private const int BufferPages = 32;

        private readonly Endpoint _session;
        private readonly ulong _firstSector;

        public Volume(string name, ulong firstBlock, ulong blocks, uint blockBytes, Endpoint session)
        {
            Name = name;
            Blocks = blocks;
            BlockBytes = blockBytes;
            _firstSector = firstBlock * (blockBytes / SectorBytes);
            _session = session;
            Device = new BlockDeviceProxy(session);
        }

        public string Name { get; }

        public ulong Blocks { get; }

        public uint BlockBytes { get; }

        public BlockDeviceProxy Device { get; }

        public void Close() => _session.Close();

        /// <summary>Whether the blocks hold what the host wrote there, or with <paramref name="isChanged"/> what <see cref="Write"/> does.</summary>
        public bool Holds(ulong block, uint count, bool isChanged)
        {
            var buffer = PageBuffer.Allocate(BufferPages, out _);
            if (buffer == null)
                return false;
            var status = Device.Read(block, count, buffer.Detach(), out var returned);
            if (status != Status.Ok)
            {
                Debug.Print("reading block " + block + " gave status " + (ulong)status);
                return false;
            }

            buffer = PageBuffer.Open(returned, out _);
            var data = new byte[count * BlockBytes];
            var ok = buffer != null && buffer.Read(0, data) == Status.Ok;
            buffer?.Close();
            for (var i = 0; ok && i < data.Length; i++)
            {
                ok = data[i] == Pattern(block, i, isChanged);
                if (!ok)
                    Debug.Print("byte " + i + " from block " + block + " is " + data[i] + " and not " + Pattern(block, i, isChanged));
            }

            return ok;
        }

        public Status Write(ulong block, uint count)
        {
            var data = new byte[count * BlockBytes];
            for (var i = 0; i < data.Length; i++)
                data[i] = Pattern(block, i, true);
            var buffer = PageBuffer.Allocate(BufferPages, out var status);
            if (buffer == null)
                return status;
            buffer.Write(0, data);
            status = Device.Write(block, count, buffer.Detach(), out var returned);
            return returned.Close() == Status.Ok ? status : Status.InvalidHandle;
        }

        /// <summary>A read whose data does not matter.</summary>
        public Status Ask(ulong block, uint count)
        {
            var buffer = PageBuffer.Allocate(BufferPages, out var status);
            if (buffer == null)
                return status;
            var memory = buffer.Detach();
            status = Device.Read(block, count, memory, out var returned);
            // It never left when nobody was there to take it.
            return (returned.IsValid ? returned : memory).Close() == Status.Ok ? status : Status.InvalidHandle;
        }

        // As the host's VolumeTests writes it.
        private byte Pattern(ulong block, int offset, bool isChanged)
        {
            var sector = _firstSector + block * (BlockBytes / SectorBytes) + (ulong)(offset / SectorBytes);
            var value = (byte)(sector * 31 + (ulong)(offset % SectorBytes) * 7);
            return isChanged ? (byte)~value : value;
        }
    }
}
