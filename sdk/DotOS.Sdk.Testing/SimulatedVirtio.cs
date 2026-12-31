using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using DotOS.Drivers;

namespace DotOS.Sdk.Testing
{
    /// <summary>How a <see cref="SimulatedVirtioPci"/> breaks the rules, for a test that its driver copes.</summary>
    public enum VirtioFault
    {
        None,

        /// <summary>Uses a request that was never given to it.</summary>
        WrongRequest,

        /// <summary>Claims to have written more than the request had room for.</summary>
        TooLong,

        /// <summary>Says it finished more requests than it was given.</summary>
        TooMany,

        /// <summary>Uses the same request twice.</summary>
        Twice,

        /// <summary>Never finishes a reset.</summary>
        StuckReset,

        /// <summary>Does not take the features the driver chose.</summary>
        RefusesFeatures,

        /// <summary>Has no room to map an MSI-X vector.</summary>
        NoVectors,
    }

    /// <summary>A piece of a request, as the simulated device follows it in memory.</summary>
    public readonly record struct SimulatedSegment(ulong Address, int Length, bool DeviceWrites);

    /// <summary>
    /// The device's side of virtio over PCI (#61; VIRTIO 1.2 §4.1, §2.7), for host tests of a driver written on
    /// <see cref="VirtioPciDevice"/> and <see cref="Virtqueue"/>: configuration space, the register structures in BAR 4,
    /// MSI-X in BAR 1, and split queues in a <see cref="HostMemory"/>. A device derives from it and answers
    /// <see cref="Serve"/>. It acts at once, on the thread that notifies it, and raises <see cref="Interrupt"/> itself when
    /// the driver mapped a vector to the queue. It is written from the specification, not from the driver's code.
    /// </summary>
    public abstract class SimulatedVirtioPci
    {
        private const int CommonAt = 0x0000;
        private const int IsrAt = 0x1000;
        private const int DeviceAt = 0x2000;
        private const int NotifyAt = 0x3000;
        private const int NotifyMultiplier = 4;
        private const int StructureBytes = 0x1000;
        private const int Vectors = 2;
        private const ushort NoVector = 0xFFFF;

        private readonly Queue[] _queues;
        private readonly byte[] _configuration;
        private readonly HostRegisterBlock _msix = new(0x1000);
        private readonly Registers _registers;
        private ulong _driverFeatures;

        protected SimulatedVirtioPci(HostMemory memory, ushort virtioId, int queues, ushort queueSize, ulong features, byte[] configuration)
        {
            Memory = memory;
            Features = features | VirtioPciDevice.FeatureVersion1;
            MaxQueueSize = queueSize;
            _configuration = configuration;
            _queues = new Queue[queues];
            _registers = new Registers(this);
            Configuration = new PciConfig(BuildConfiguration(virtioId));
            ResetDevice();
        }

        /// <summary>Its PCI configuration space.</summary>
        public PciConfig Configuration { get; }

        /// <summary>The interrupt it raises; give its MSI to <see cref="VirtioPciDevice.UseMsiX"/>.</summary>
        public HostIrq Interrupt { get; } = new();

        /// <summary>What it offers; a test may change it before the driver negotiates.</summary>
        public ulong Features { get; set; }

        public ushort MaxQueueSize { get; }

        public VirtioFault Fault { get; set; }

        /// <summary>Notifications it received.</summary>
        public int Notifications { get; private set; }

        public VirtioStatus State => (VirtioStatus)_registers.Bytes[CommonAt + 20];

        /// <summary>Whether it could still reach memory when its driver last reset it: that of the driver before, then (#169).</summary>
        public bool WasBusMasterAtReset { get; private set; }

        /// <summary>The features both sides agreed on.</summary>
        protected ulong Accepted => _driverFeatures;

        protected HostMemory Memory { get; }

        /// <summary>Its BARs, as <see cref="VirtioPciDevice.Open(PciConfig, Func{int, RegisterBlock}, out VirtioPciDevice)"/> asks for them.</summary>
        public RegisterBlock Bar(int index) => index == 1 ? _msix : index == 4 ? _registers : null;

        /// <summary>Changes its own configuration, and interrupts when the driver mapped a vector to that.</summary>
        protected void ChangeConfiguration(int at, ushort value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(_configuration.AsSpan(at), value);
            BinaryPrimitives.WriteUInt16LittleEndian(_registers.Bytes[(DeviceAt + at)..], value);
            _registers.Bytes[CommonAt + 21]++;
            if (BinaryPrimitives.ReadUInt16LittleEndian(_registers.Bytes[(CommonAt + 16)..]) != NoVector)
                Interrupt.Raise();
        }

        /// <summary>Takes the device away, as when it is pulled out: every register reads as all ones.</summary>
        public void Remove()
        {
            _registers.Gone = _msix.Gone = true;
            ((HostRegisterBlock)Configuration.Space).Gone = true;
        }

        /// <summary>
        /// Carries out one request on queue <paramref name="queue"/> and says how many bytes it wrote; false to keep it, for
        /// <see cref="Serve"/> to be offered again at the next notification or <see cref="Poll"/>.
        /// </summary>
        protected abstract bool Serve(int queue, IReadOnlyList<SimulatedSegment> segments, out int written);

        /// <summary>Looks at queue <paramref name="index"/> again, as when the device has something new to say.</summary>
        protected void Poll(int index)
        {
            ref var queue = ref _queues[index];
            if (!queue.Enabled || (State & VirtioStatus.DriverOk) == 0)
                return;
            var available = BinaryPrimitives.ReadUInt16LittleEndian(Memory.At(queue.Available + 2, 2));
            var used = false;
            while (queue.Seen != available)
            {
                var head = BinaryPrimitives.ReadUInt16LittleEndian(Memory.At(queue.Available + 4 + 2 * (ulong)(queue.Seen % queue.Size), 2));
                if (!Serve(index, Follow(queue, head), out var written))
                    break;
                queue.Seen++;
                used = true;
                switch (Fault)
                {
                    case VirtioFault.WrongRequest:
                        Use(ref queue, (uint)queue.Size + 7, (uint)written);
                        break;
                    case VirtioFault.TooLong:
                        Use(ref queue, head, uint.MaxValue);
                        break;
                    case VirtioFault.TooMany:
                        Use(ref queue, head, (uint)written);
                        queue.Used += 5;
                        BinaryPrimitives.WriteUInt16LittleEndian(Memory.At(queue.UsedRing + 2, 2), queue.Used);
                        break;
                    case VirtioFault.Twice:
                        Use(ref queue, head, (uint)written);
                        Use(ref queue, head, (uint)written);
                        break;
                    default:
                        Use(ref queue, head, (uint)written);
                        break;
                }
            }

            if (used && queue.Vector != NoVector && (BinaryPrimitives.ReadUInt16LittleEndian(Memory.At(queue.Available, 2)) & 1) == 0)
                Interrupt.Raise();
        }

        private void Use(ref Queue queue, uint head, uint written)
        {
            var element = Memory.At(queue.UsedRing + 4 + 8 * (ulong)(queue.Used % queue.Size), 8);
            BinaryPrimitives.WriteUInt32LittleEndian(element, head);
            BinaryPrimitives.WriteUInt32LittleEndian(element[4..], written);
            queue.Used++;
            BinaryPrimitives.WriteUInt16LittleEndian(Memory.At(queue.UsedRing + 2, 2), queue.Used);
        }

        private List<SimulatedSegment> Follow(in Queue queue, ushort head)
        {
            var segments = new List<SimulatedSegment>();
            for (var at = head; ;)
            {
                if (at >= queue.Size || segments.Count == queue.Size)
                    throw new InvalidOperationException("the driver's descriptor chain leaves the table or loops");
                var descriptor = Memory.At(queue.Descriptors + 16 * (ulong)at, 16);
                var flags = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[12..]);
                var writes = (flags & 2) != 0;
                if (!writes && segments.Count > 0 && segments[^1].DeviceWrites)
                    throw new InvalidOperationException("the driver put a segment to read after one to write");
                segments.Add(new SimulatedSegment(BinaryPrimitives.ReadUInt64LittleEndian(descriptor),
                    (int)BinaryPrimitives.ReadUInt32LittleEndian(descriptor[8..]), writes));
                if ((flags & 1) == 0)
                    return segments;
                at = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[14..]);
            }
        }

        /// <summary>The machine sleeps: the device forgets its queues and what was agreed on.</summary>
        public void LosePower() => ResetDevice();

        private void ResetDevice()
        {
            for (var i = 0; i < _queues.Length; i++)
                _queues[i] = new Queue { Size = MaxQueueSize, Vector = NoVector };
            _driverFeatures = 0;
            var common = _registers.Bytes[..56];
            common.Clear();
            BinaryPrimitives.WriteUInt16LittleEndian(common[16..], NoVector);
            BinaryPrimitives.WriteUInt16LittleEndian(common[18..], (ushort)_queues.Length);
            _configuration.CopyTo(_registers.Bytes[DeviceAt..]);
        }

        private HostRegisterBlock BuildConfiguration(ushort virtioId)
        {
            var space = new HostRegisterBlock(4096);
            var bytes = space.Bytes;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, 0x1AF4);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes[2..], (ushort)(0x1040 + virtioId));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes[6..], 1 << 4);
            bytes[8] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[0x14..], 0x8000_0000);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[0x20..], 0x9000_0004);       // 64-bit, with BAR 5 its upper half
            bytes[0x34] = 0x40;
            Capability(bytes, 0x40, 0x54, 1, CommonAt, 56, 16);
            Capability(bytes, 0x54, 0x64, 3, IsrAt, 1, 16);
            Capability(bytes, 0x64, 0x74, 4, DeviceAt, _configuration.Length, 16);
            Capability(bytes, 0x74, 0x88, 2, NotifyAt, _queues.Length * NotifyMultiplier, 20);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[0x84..], NotifyMultiplier);
            bytes[0x88] = PciConfig.CapabilityMsiX;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes[0x8A..], Vectors - 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes[0x8C..], 1);                 // its table: BAR 1, offset 0
            return space;
        }

        private static void Capability(Span<byte> space, int at, byte next, byte type, int offset, int length, byte bytes)
        {
            space[at] = 0x09;
            space[at + 1] = next;
            space[at + 2] = bytes;
            space[at + 3] = type;
            space[at + 4] = 4;
            BinaryPrimitives.WriteUInt32LittleEndian(space[(at + 8)..], (uint)offset);
            BinaryPrimitives.WriteUInt32LittleEndian(space[(at + 12)..], (uint)length);
        }

        private struct Queue
        {
            public ushort Size;
            public ushort Vector;
            public bool Enabled;
            public ulong Descriptors;
            public ulong Available;
            public ulong UsedRing;
            public ushort Seen;
            public ushort Used;
        }

        // BAR 4. The common structure's per-queue fields are windows on the selected queue.
        private sealed class Registers(SimulatedVirtioPci device) : HostRegisterBlock(NotifyAt + StructureBytes)
        {
            private int Selected => BinaryPrimitives.ReadUInt16LittleEndian(Bytes[22..]);

            protected override void Reading(int offset, int width)
            {
                if (offset == 4)
                {
                    var select = BinaryPrimitives.ReadUInt32LittleEndian(Bytes);
                    BinaryPrimitives.WriteUInt32LittleEndian(Bytes[4..], select < 2 ? (uint)(device.Features >> (int)(32 * select)) : 0);
                }
                else if (offset is >= 24 and < 32)
                {
                    var exists = Selected < device._queues.Length;
                    var queue = exists ? device._queues[Selected] : default;
                    BinaryPrimitives.WriteUInt16LittleEndian(Bytes[24..], queue.Size);
                    BinaryPrimitives.WriteUInt16LittleEndian(Bytes[26..], exists ? queue.Vector : NoVector);
                    BinaryPrimitives.WriteUInt16LittleEndian(Bytes[28..], queue.Enabled ? (ushort)1 : (ushort)0);
                    BinaryPrimitives.WriteUInt16LittleEndian(Bytes[30..], (ushort)Selected);
                }
            }

            protected override void Written(int offset, int width)
            {
                if (offset >= NotifyAt)
                {
                    device.Notifications++;
                    device.Poll(BinaryPrimitives.ReadUInt16LittleEndian(Bytes[offset..]));
                    return;
                }

                if (offset == 20)
                {
                    WriteStatus();
                    return;
                }

                if (offset == 12)
                {
                    var select = (int)BinaryPrimitives.ReadUInt32LittleEndian(Bytes[8..]);
                    var shift = 32 * select;
                    device._driverFeatures = (device._driverFeatures & ~(0xFFFF_FFFFUL << shift)) | (ulong)BinaryPrimitives.ReadUInt32LittleEndian(Bytes[12..]) << shift;
                }

                if (offset == 16 && (device.Fault == VirtioFault.NoVectors || BinaryPrimitives.ReadUInt16LittleEndian(Bytes[16..]) >= Vectors))
                    BinaryPrimitives.WriteUInt16LittleEndian(Bytes[16..], NoVector);
                if (offset < 24 || offset >= 56 || Selected >= device._queues.Length)
                    return;
                ref var queue = ref device._queues[Selected];
                var value16 = BinaryPrimitives.ReadUInt16LittleEndian(Bytes[offset..]);
                switch (offset)
                {
                    case 24:
                        queue.Size = value16;
                        break;
                    case 26:
                        queue.Vector = device.Fault == VirtioFault.NoVectors || value16 >= Vectors ? NoVector : value16;
                        break;
                    case 28 when value16 == 1:
                        queue.Descriptors = BinaryPrimitives.ReadUInt64LittleEndian(Bytes[32..]);
                        queue.Available = BinaryPrimitives.ReadUInt64LittleEndian(Bytes[40..]);
                        queue.UsedRing = BinaryPrimitives.ReadUInt64LittleEndian(Bytes[48..]);
                        if (queue.Descriptors % 16 != 0 || queue.Available % 2 != 0 || queue.UsedRing % 4 != 0)
                            throw new InvalidOperationException("the driver's queue is not aligned");
                        queue.Enabled = true;
                        break;
                }
            }

            private void WriteStatus()
            {
                if (Bytes[20] == 0)
                {
                    device.WasBusMasterAtReset = (device.Configuration.Command & PciCommand.BusMaster) != 0;
                    device.ResetDevice();
                    if (device.Fault == VirtioFault.StuckReset)
                        Bytes[20] = (byte)VirtioStatus.Acknowledge;
                    return;
                }

                var refused = device.Fault == VirtioFault.RefusesFeatures || (device._driverFeatures & ~device.Features) != 0
                    || (device._driverFeatures & VirtioPciDevice.FeatureVersion1) == 0;
                if (((VirtioStatus)Bytes[20] & VirtioStatus.FeaturesOk) != 0 && refused)
                    Bytes[20] &= unchecked((byte)~(byte)VirtioStatus.FeaturesOk);
            }
        }
    }

    /// <summary>
    /// A virtio disk in memory (#61, plan §16; VIRTIO 1.2 §5.2): one queue, read, write and flush. What a flush has not yet
    /// covered is in <see cref="Data"/> but not in <see cref="Durable"/>, so a test can see a driver forget to flush.
    /// </summary>
    public sealed class SimulatedVirtioBlk : SimulatedVirtioPci
    {
        /// <summary>VIRTIO_BLK_F_FLUSH.</summary>
        public const ulong FeatureFlush = 1UL << 9;

        /// <summary>VIRTIO_BLK_F_RO: writes then fail; a test adds it to <see cref="SimulatedVirtioPci.Features"/>.</summary>
        public const ulong FeatureReadOnly = 1UL << 5;

        /// <summary>VIRTIO_BLK_F_BLK_SIZE, offered when the disk is made with a block size.</summary>
        public const ulong FeatureBlockSize = 1UL << 6;

        public const int SectorBytes = 512;
        public const uint TypeIn = 0;
        public const uint TypeOut = 1;
        public const uint TypeFlush = 4;
        public const byte StatusOk = 0;
        public const byte StatusError = 1;
        public const byte StatusUnsupported = 2;

        private const ushort VirtioId = 2;
        private const int HeaderBytes = 16;

        public SimulatedVirtioBlk(HostMemory memory, int sectors, ushort queueSize = 64, int blockBytes = 0)
            : base(memory, VirtioId, 1, queueSize, FeatureFlush | (blockBytes == 0 ? 0 : FeatureBlockSize), Capacity(sectors, blockBytes))
        {
            Data = new byte[sectors * SectorBytes];
            Durable = new byte[sectors * SectorBytes];
        }

        public byte[] Data { get; }

        public byte[] Durable { get; }

        /// <summary>A sector whose reads and writes fail; -1 for none.</summary>
        public long BadSector { get; set; } = -1;

        /// <summary>It takes requests and never finishes them.</summary>
        public bool Hangs { get; set; }

        protected override bool Serve(int queue, IReadOnlyList<SimulatedSegment> segments, out int written)
        {
            written = 0;
            if (Hangs)
                return false;
            var last = segments[^1];
            if (segments[0].DeviceWrites || segments[0].Length < HeaderBytes || !last.DeviceWrites)
                throw new InvalidOperationException("a block request needs a header to read and a status byte to write");
            var header = Memory.At(segments[0].Address, HeaderBytes);
            var type = BinaryPrimitives.ReadUInt32LittleEndian(header);
            var sector = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
            written = 1;
            byte status;
            if (type == TypeFlush && (Accepted & FeatureFlush) != 0)
            {
                Data.CopyTo(Durable, 0);
                status = StatusOk;
            }
            else
            {
                status = type is TypeIn or TypeOut ? Transfer(type == TypeIn, sector, segments, ref written) : StatusUnsupported;
            }

            Memory.At(last.Address + (ulong)last.Length - 1, 1)[0] = status;
            return true;
        }

        private byte Transfer(bool read, ulong sector, IReadOnlyList<SimulatedSegment> segments, ref int written)
        {
            var bytes = 0;
            for (var i = 1; i < segments.Count - 1; i++)
                bytes += segments[i].Length;
            var sectors = (ulong)Data.Length / SectorBytes;
            var count = (ulong)bytes / SectorBytes;
            if (bytes == 0 || bytes % SectorBytes != 0 || (!read && (Accepted & FeatureReadOnly) != 0) || sector > sectors || count > sectors - sector)
                return StatusError;
            if (BadSector >= 0 && (ulong)BadSector >= sector && (ulong)BadSector < sector + count)
                return StatusError;
            var at = (int)sector * SectorBytes;
            for (var i = 1; i < segments.Count - 1; i++)
            {
                var memory = Memory.At(segments[i].Address, segments[i].Length);
                if (segments[i].DeviceWrites != read)
                    return StatusError;
                if (read)
                    Data.AsSpan(at, memory.Length).CopyTo(memory);
                else
                    memory.CopyTo(Data.AsSpan(at));
                at += memory.Length;
            }

            if (read)
                written += bytes;
            return StatusOk;
        }

        private static byte[] Capacity(int sectors, int blockBytes)
        {
            var configuration = new byte[24];
            BinaryPrimitives.WriteUInt64LittleEndian(configuration, (ulong)sectors);
            BinaryPrimitives.WriteUInt32LittleEndian(configuration.AsSpan(20), (uint)blockBytes);
            return configuration;
        }
    }
}
