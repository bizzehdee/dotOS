#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>What the kernel made of one access (#63).</summary>
    internal enum AmlAccess
    {
        Done,
        Refused,
        NoAnswer,

        /// <summary>There is nothing of that kind here: no ports, or no such PCI segment or bus.</summary>
        Absent,
    }

    /// <summary>One access as the kernel does it: naturally aligned, at most 4 bytes except in memory.</summary>
    internal delegate AmlAccess AmlAccessor(AmlSpace space, ulong address, int bytes, bool write, ref ulong value);

    /// <summary>
    /// Fits an access of a region to what the kernel does at once (#63). What is not aligned, or is too wide, goes in parts, the
    /// lowest first. A refused port reads as 0 and drops what is written, as in ACPICA: firmware writes debug codes to
    /// ports in the middle of methods that matter. Any other refusal fails.
    /// </summary>
    internal static class AmlRegionAccess
    {
        private const int WidestInMemory = 8;
        private const int WidestElsewhere = 4;

        /// <param name="refused">Whether any of it was refused, for the log.</param>
        public static AmlError Access(AmlAccessor accessor, AmlSpace space, ulong address, int bytes, bool write, ref ulong value, out bool refused)
        {
            refused = false;
            if (space is not (AmlSpace.SystemMemory or AmlSpace.SystemIo or AmlSpace.PciConfig))
                return AmlError.NoHandler;
            var widest = space == AmlSpace.SystemMemory ? WidestInMemory : WidestElsewhere;
            var part = bytes;
            // Ports take any address.
            if (space != AmlSpace.SystemIo && address % (ulong)bytes != 0)
                part = 1;
            else if (part > widest)
                part = widest;

            ulong result = 0;
            for (var at = 0; at < bytes; at += part)
            {
                var error = Part(accessor, space, address + (ulong)at, part, write, value >> (8 * at), ref refused, out var read);
                if (error != AmlError.None)
                    return error;
                result |= read << (8 * at);
            }

            if (!write)
                value = result;
            return AmlError.None;
        }

        private static AmlError Part(AmlAccessor accessor, AmlSpace space, ulong address, int bytes, bool write, ulong datum, ref bool refused, out ulong read)
        {
            read = 0;
            var value = write ? datum & (bytes == 8 ? ulong.MaxValue : (1UL << (8 * bytes)) - 1) : 0;
            switch (accessor(space, address, bytes, write, ref value))
            {
                case AmlAccess.Done:
                    read = write ? 0 : value;
                    return AmlError.None;
                case AmlAccess.NoAnswer:
                    return AmlError.NoAnswer;
                case AmlAccess.Absent:
                    return AmlError.NoHandler;
            }

            refused = true;
            if (space != AmlSpace.SystemIo)
                return AmlError.Refused;
            // Some of its ports may be allowed.
            for (var i = 0; bytes > 1 && i < bytes; i++)
            {
                var error = Part(accessor, space, address + (ulong)i, 1, write, datum >> (8 * i), ref refused, out var one);
                if (error != AmlError.None)
                    return error;
                read |= one << (8 * i);
            }

            return AmlError.None;
        }
    }
}
