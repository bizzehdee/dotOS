#nullable enable
using System;
using System.Threading;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers
{
    /// <summary>The device status bits of a virtio device (VIRTIO 1.2 §2.1).</summary>
    [Flags]
    public enum VirtioStatus : byte
    {
        None = 0,
        Acknowledge = 1,
        Driver = 2,
        DriverOk = 4,
        FeaturesOk = 8,
        NeedsReset = 64,
        Failed = 128,
    }

    /// <summary>
    /// A modern virtio device on PCI (#61; VIRTIO 1.2 §4.1): finds its register structures through the vendor capabilities,
    /// resets it, negotiates features, enables <see cref="Virtqueue"/>s and notifies them. Legacy devices are not supported.
    /// The order is <see cref="Open"/>, <see cref="Negotiate"/>, <see cref="EnableQueue"/> for each, <see cref="Start"/>.
    /// </summary>
    /// <remarks>
    /// What a capability says is checked against the BAR it names before anything is read through it, so a bad device gives
    /// a <see cref="Status"/>, not an access outside the block, which would end the driver.
    /// </remarks>
    public sealed partial class VirtioPciDevice
    {
        /// <summary>VIRTIO_F_VERSION_1: every modern device; always negotiated.</summary>
        public const ulong FeatureVersion1 = 1UL << 32;

        /// <summary>
        /// VIRTIO_F_ACCESS_PLATFORM: the device goes through the IOMMU as any other does (#73). Always accepted when offered, since an
        /// address from the SDK is the one that the device is to use; a device that does not offer it is not held back by an IOMMU.
        /// </summary>
        public const ulong FeatureAccessPlatform = 1UL << 33;

        /// <summary>The MSI-X vector for no interrupt (§4.1.5.1.2).</summary>
        public const ushort NoVector = 0xFFFF;

        private const byte CapabilityVendor = 0x09;
        private const byte TypeCommon = 1;
        private const byte TypeNotify = 2;
        private const byte TypeDevice = 4;
        private const int Bars = 6;
        private const ulong CommonBytes = 56;

        // The common configuration (§4.1.4.3).
        private const ulong DeviceFeatureSelect = 0;
        private const ulong DeviceFeature = 4;
        private const ulong DriverFeatureSelect = 8;
        private const ulong DriverFeature = 12;
        private const ulong ConfigVector = 16;
        private const ulong QueueCount = 18;
        private const ulong DeviceStatus = 20;
        private const ulong ConfigGeneration = 21;
        private const ulong QueueSelect = 22;
        private const ulong QueueSizeAt = 24;
        private const ulong QueueVector = 26;
        private const ulong QueueEnable = 28;
        private const ulong QueueNotifyOffset = 30;
        private const ulong QueueDescriptors = 32;
        private const ulong QueueAvailable = 40;
        private const ulong QueueUsed = 48;

        private const int ResetPolls = 1000;
        private const int GenerationTries = 100;

        private readonly PciConfig _config;
        private readonly Func<int, RegisterBlock?> _bars;
        private readonly RegisterBlock?[] _mapped = new RegisterBlock?[Bars];
        private Region _common;
        private Region _notify;
        private Region _device;
        private uint _notifyMultiplier;
        private ulong[] _notifyAt = new ulong[0];

        private VirtioPciDevice(PciConfig config, Func<int, RegisterBlock?> bars)
        {
            _config = config;
            _bars = bars;
        }

        /// <summary>
        /// Finds the device's structures. <paramref name="bars"/> gives the block of a BAR by its number, or null; it is
        /// asked once for each. <see cref="Status.NotFound"/> for a device without the modern structures,
        /// <see cref="Status.InvalidArgument"/> for one whose structures do not fit their BARs.
        /// </summary>
        public static Status Open(PciConfig config, Func<int, RegisterBlock?> bars, out VirtioPciDevice? device)
        {
            device = null;
            var opened = new VirtioPciDevice(config, bars);
            // Until its reset (Negotiate) it may still have the queues of a driver that was killed, in memory that is somebody else's now (#169).
            config.Disable(PciCommand.BusMaster);
            config.Enable(PciCommand.MemorySpace);
            var status = opened.FindStructures();
            if (status == Status.Ok)
                device = opened;
            return status;
        }

        /// <summary>How many queues the device has.</summary>
        public int Queues => _common.Block!.Read16(_common.At + QueueCount);

        public VirtioStatus DeviceState => (VirtioStatus)_common.Block!.Read8(_common.At + DeviceStatus);

        /// <summary>The device is gone, or says it cannot go on until it is reset.</summary>
        public bool IsUnusable => _config.IsGone || (DeviceState & VirtioStatus.NeedsReset) != 0;

        /// <summary>
        /// Resets the device and waits until it has (§2.4): it then holds no queue, so the driver may free its memory.
        /// <see cref="Status.TimedOut"/> if it never finishes.
        /// </summary>
        public Status Reset()
        {
            _common.Block!.Write8(_common.At + DeviceStatus, 0);
            for (var i = 0; i < ResetPolls; i++)
            {
                if (DeviceState == VirtioStatus.None)
                    return Status.Ok;
                if (_config.IsGone)
                    return Status.DeviceRemoved;
                Thread.Sleep(1);
            }

            return Status.TimedOut;
        }

        /// <summary>
        /// Resets the device and agrees on features (§3.1.1): VERSION_1, ACCESS_PLATFORM and whatever of <paramref name="wanted"/> it offers,
        /// in <paramref name="accepted"/>. <see cref="Status.NotImplemented"/> without VERSION_1, or when the device refuses
        /// the set.
        /// </summary>
        public Status Negotiate(ulong wanted, out ulong accepted)
        {
            accepted = 0;
            var status = Reset();
            if (status != Status.Ok)
                return status;
            _config.Enable(PciCommand.BusMaster);
            SetStatus(VirtioStatus.Acknowledge);
            SetStatus(VirtioStatus.Driver);
            var common = _common.Block!;
            common.Write32(_common.At + DeviceFeatureSelect, 0);
            ulong offered = common.Read32(_common.At + DeviceFeature);
            common.Write32(_common.At + DeviceFeatureSelect, 1);
            offered |= (ulong)common.Read32(_common.At + DeviceFeature) << 32;
            if ((offered & FeatureVersion1) == 0)
                return Fail(Status.NotImplemented);
            var chosen = offered & (wanted | FeatureVersion1 | FeatureAccessPlatform);
            common.Write32(_common.At + DriverFeatureSelect, 0);
            common.Write32(_common.At + DriverFeature, (uint)chosen);
            common.Write32(_common.At + DriverFeatureSelect, 1);
            common.Write32(_common.At + DriverFeature, (uint)(chosen >> 32));
            SetStatus(VirtioStatus.FeaturesOk);
            if ((DeviceState & VirtioStatus.FeaturesOk) == 0)
                return Fail(Status.NotImplemented);
            _notifyAt = new ulong[Queues];
            accepted = chosen;
            return Status.Ok;
        }

        /// <summary>The largest size of queue <paramref name="index"/>; 0 when the device has none.</summary>
        public int MaxQueueSize(int index)
        {
            if (index < 0 || index >= _notifyAt.Length)
                return 0;
            _common.Block!.Write16(_common.At + QueueSelect, (ushort)index);
            return _common.Block!.Read16(_common.At + QueueSizeAt);
        }

        /// <summary>
        /// Points MSI-X entry 0 at an interrupt (an <c>Irq</c>'s MSI) for queues enabled with vector 0.
        /// <see cref="Status.NotFound"/> without MSI-X; the driver then polls.
        /// </summary>
        public Status UseMsiX(ulong address, uint data)
        {
            if (!_config.TryFindMsiXTable(out var bar, out var offset, out _))
                return Status.NotFound;
            var table = bar < Bars ? Map(bar) : null;
            if (table == null || offset + 16 > table.Length)
                return Status.InvalidArgument;
            var status = _config.EnableMsiX(table, 0, address, data);
            if (status == Status.Ok)
                _common.Block!.Write16(_common.At + ConfigVector, NoVector);
            return status;
        }

        /// <summary>
        /// Has the device interrupt through <paramref name="vector"/> when its own configuration changes (§4.1.5.1.2). After
        /// <see cref="Negotiate"/>, whose reset takes the vector away.
        /// </summary>
        public Status InterruptOnChange(ushort vector)
        {
            _common.Block!.Write16(_common.At + ConfigVector, vector);
            return _common.Block!.Read16(_common.At + ConfigVector) == vector ? Status.Ok : Status.QuotaExceeded;
        }

        /// <summary>
        /// Gives the device <paramref name="queue"/> as its queue <paramref name="index"/>, interrupting through
        /// <paramref name="vector"/> (<see cref="NoVector"/>: never). After <see cref="Negotiate"/>, before <see cref="Start"/>.
        /// </summary>
        public Status EnableQueue(int index, Virtqueue queue, ushort vector)
        {
            var most = MaxQueueSize(index);         // selects it
            if (most == 0)
                return Status.NotFound;
            if (queue.Size > most)
                return Status.InvalidArgument;
            var common = _common.Block!;
            common.Write16(_common.At + QueueSizeAt, (ushort)queue.Size);
            common.Write16(_common.At + QueueVector, vector);
            if (common.Read16(_common.At + QueueVector) != vector)
                return Status.QuotaExceeded;        // the device had no room for the mapping (§4.1.5.1.2)
            var notify = common.Read16(_common.At + QueueNotifyOffset) * (ulong)_notifyMultiplier;
            if (notify + 2 > _notify.Length || ((_notify.At + notify) & 1) != 0)
                return Status.InvalidArgument;
            WriteAddress(QueueDescriptors, queue.DescriptorAddress);
            WriteAddress(QueueAvailable, queue.AvailableAddress);
            WriteAddress(QueueUsed, queue.UsedAddress);
            common.Write16(_common.At + QueueEnable, 1);
            _notifyAt[index] = _notify.At + notify;
            return Status.Ok;
        }

        /// <summary>The device may use its queues from here on (DRIVER_OK).</summary>
        public void Start() => SetStatus(VirtioStatus.DriverOk);

        /// <summary>Tells the device queue <paramref name="index"/> has new requests, when <see cref="Virtqueue.Publish"/> says to.</summary>
        public void Notify(int index) => _notify.Block!.Write16(_notifyAt[index], (ushort)index);

        /// <summary>The device's own configuration, by offset; false outside it or without one.</summary>
        public bool TryReadConfig32(ulong offset, out uint value)
        {
            value = 0;
            if (_device.Block == null || offset + 4 > _device.Length || ((_device.At + offset) & 3) != 0)
                return false;
            value = _device.Block.Read32(_device.At + offset);
            return true;
        }

        /// <summary>As two halves that belong together: read again while the configuration's generation changes (§2.5).</summary>
        public bool TryReadConfig64(ulong offset, out ulong value)
        {
            value = 0;
            for (var i = 0; i < GenerationTries; i++)
            {
                var before = _common.Block!.Read8(_common.At + ConfigGeneration);
                if (!TryReadConfig32(offset, out var low) || !TryReadConfig32(offset + 4, out var high))
                    return false;
                value = low | (ulong)high << 32;
                if (_common.Block!.Read8(_common.At + ConfigGeneration) == before)
                    return true;
            }

            return false;
        }

        private Status FindStructures()
        {
            // Bounded: a device's list may loop.
            var at = _config.FindCapability(CapabilityVendor);
            for (var i = 0; at != 0 && i < PciConfig.MaxCapabilities; i++, at = _config.NextCapability(at, CapabilityVendor))
            {
                var space = _config.Space;
                var type = space.Read8(at + 3);
                var bar = space.Read8(at + 4);
                if (bar >= Bars || (type != TypeCommon && type != TypeNotify && type != TypeDevice))
                    continue;
                // The first of each type is the one to use (§4.1.4.1).
                if ((type == TypeCommon ? _common : type == TypeNotify ? _notify : _device).Block != null)
                    continue;
                var block = Map(bar);
                if (block == null)
                    return Status.InvalidArgument;
                var region = new Region(block, space.Read32(at + 8), space.Read32(at + 12));
                if (region.At + region.Length > block.Length || (region.At & (type == TypeNotify ? 1UL : 3UL)) != 0
                    || (type == TypeCommon && region.Length < CommonBytes))
                    return Status.InvalidArgument;
                if (type == TypeCommon)
                    _common = region;
                else if (type == TypeDevice)
                    _device = region;
                else
                {
                    _notify = region;
                    _notifyMultiplier = space.Read32(at + 16);
                }
            }

            return _common.Block != null && _notify.Block != null ? Status.Ok : Status.NotFound;
        }

        private RegisterBlock? Map(int bar) => _mapped[bar] ??= _bars(bar);

        private void SetStatus(VirtioStatus bit) => _common.Block!.Write8(_common.At + DeviceStatus, (byte)(DeviceState | bit));

        private Status Fail(Status why)
        {
            SetStatus(VirtioStatus.Failed);
            return why;
        }

        // The common configuration's 64-bit fields are written as two halves (§4.1.3.1).
        private void WriteAddress(ulong field, ulong address)
        {
            _common.Block!.Write32(_common.At + field, (uint)address);
            _common.Block!.Write32(_common.At + field + 4, (uint)(address >> 32));
        }

        private readonly struct Region
        {
            public Region(RegisterBlock block, ulong at, ulong length)
            {
                Block = block;
                At = at;
                Length = length;
            }

            public RegisterBlock? Block { get; }

            public ulong At { get; }

            public ulong Length { get; }
        }
    }
}
