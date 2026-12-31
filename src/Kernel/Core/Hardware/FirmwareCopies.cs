using DotKernel.Core.Boot;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;
using DotKernel.Core.Threading;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// The firmware's tables for user-mode platform drivers (#52): read-only copies, as memory objects, of the ACPI tables
    /// and the device tree blob. The ACPI copy is a directory, magic <c>DKACPI1\0</c>, a 4-byte count and 4 reserved
    /// bytes, then an offset and a length (4 bytes each, little-endian) per table, followed by each table whole, 8-byte
    /// aligned: every valid entry of the RSDT or XSDT, then the DSDT the FADT names. The device-tree copy is the blob.
    /// </summary>
    internal static unsafe class FirmwareCopies
    {
        public const ulong Acpi = 1;
        public const ulong DeviceTree = 2;
        public const ulong Framebuffer = 3;
        public const ulong BootDate = 4;

        private const int MaxTables = 64;
        private const uint HeaderBytes = 16;
        private const uint EntryBytes = 8;
        private const uint FadtSignature = 0x5043_4146;     // "FACP"
        private const uint DsdtOffset = 40;
        private const uint XDsdtOffset = 140;

        /// <summary>A copy for <paramref name="owner"/>, or null when the machine has no such table or no memory is left.</summary>
        [KernelAllocates]
        public static MemoryObject TryCopy(ulong which, Process owner)
        {
            if (which == DeviceTree)
                return FirmwareTables.TryGetDeviceTreeCopy(out var blob, out var size) ? Fill(owner, blob, size, null, 0) : null;
            if (which == Framebuffer)
                return FirmwareTables.TryGetFramebuffer(out var description, out var bytes) ? Fill(owner, description, bytes, null, 0) : null;
            if (which == BootDate)
                return FirmwareTables.TryGetBootDate(out var date, out var dateBytes) ? Fill(owner, date, dateBytes, null, 0) : null;
            if (which != Acpi || !FirmwareTables.TryOpenAcpi(out var tables, out _))
                return null;

            var pointers = stackalloc ulong[MaxTables];
            var lengths = stackalloc uint[MaxTables];
            var count = 0;
            for (var i = 0; i < tables.TableCount && count < MaxTables - 1; i++)
            {
                if (!tables.TryGetTable(i, out var table, out var length))
                    continue;
                pointers[count] = (ulong)table;
                lengths[count++] = length;
                if (*(uint*)table == FadtSignature && TryDsdt(tables, table, length, out var dsdt, out var dsdtLength))
                {
                    pointers[count] = (ulong)dsdt;
                    lengths[count++] = dsdtLength;
                }
            }

            return Fill(owner, null, 0, pointers, count, lengths);
        }

        private static bool TryDsdt(AcpiTables tables, byte* fadt, uint length, out byte* dsdt, out uint dsdtLength)
        {
            dsdt = null;
            dsdtLength = 0;
            ulong physical = length >= XDsdtOffset + 8 ? LittleEndian.ReadUInt64(fadt + XDsdtOffset) : 0;
            if (physical == 0 && length >= DsdtOffset + 4)
                physical = LittleEndian.ReadUInt32(fadt + DsdtOffset);
            return physical != 0 && tables.TryMapAt(physical, out dsdt, out dsdtLength);
        }

        [KernelAllocates]
        private static MemoryObject Fill(Process owner, byte* blob, ulong size, ulong* pointers, int count, uint* lengths = null)
        {
            ulong total = size;
            if (pointers != null)
            {
                total = HeaderBytes + (ulong)count * EntryBytes;
                for (var i = 0; i < count; i++)
                    total = Align(total) + lengths[i];
            }

            var pages = (total + PhysAddr.FrameSize - 1) / PhysAddr.FrameSize;
            var quota = owner.Quota;
            var charge = Charges.MemoryObject(pages);
            if (pages == 0 || pages > MemoryObject.MaxPages || (quota != null && !quota.TryCharge(charge, 0)))
                return null;
            var copy = MemoryObject.TryCreate(owner.Id, owner.Space.HomeNode, pages);
            if (copy == null)
            {
                quota?.Refund(charge, 0);
                return null;
            }

            if (quota != null)
                copy.AttachCharge(quota, charge, 0);
            if (pointers == null)
            {
                copy.Write(0, blob, size);
                return copy;
            }

            var header = stackalloc byte[(int)HeaderBytes];
            header[0] = (byte)'D';
            header[1] = (byte)'K';
            header[2] = (byte)'A';
            header[3] = (byte)'C';
            header[4] = (byte)'P';
            header[5] = (byte)'I';
            header[6] = (byte)'1';
            header[7] = 0;
            *(uint*)(header + 8) = (uint)count;
            *(uint*)(header + 12) = 0;
            copy.Write(0, header, HeaderBytes);
            ulong at = HeaderBytes + (ulong)count * EntryBytes;
            var entry = stackalloc uint[2];
            for (var i = 0; i < count; i++)
            {
                at = Align(at);
                entry[0] = (uint)at;
                entry[1] = lengths[i];
                copy.Write(HeaderBytes + (ulong)i * EntryBytes, (byte*)entry, EntryBytes);
                copy.Write(at, (byte*)pointers[i], lengths[i]);
                at += lengths[i];
            }

            return copy;
        }

        private static ulong Align(ulong offset) => (offset + 7) & ~7UL;
    }
}
