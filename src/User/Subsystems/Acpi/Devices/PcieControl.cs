#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>
    /// Asks the firmware for a PCI Express host bridge's native control with <c>_OSC</c> (#65; PCI Firmware Specification, "_OSC"): the
    /// query first, until the firmware takes nothing more away, then the request itself.
    /// </summary>
    internal static class PcieControl
    {
        public const uint HotPlug = 1 << 0;
        public const uint Pme = 1 << 2;
        public const uint Aer = 1 << 3;

        /// <summary>The PCI Express capability structure, and with it ASPM; without it the rest cannot be used.</summary>
        public const uint Capability = 1 << 4;

        private const uint Wanted = HotPlug | Pme | Aer | Capability;

        // What the system says it can deal with: extended configuration space, ASPM, clock power management, segments and MSIs.
        private const uint Supported = 1 << 0 | 1 << 1 | 1 << 2 | 1 << 3 | 1 << 4;

        private const uint Query = 1;
        private const uint Failed = 0x02 | 0x04 | 0x08;     // the request, the UUID, or the revision
        private const ulong Revision = 1;
        private const int Words = 3;
        private const int MostQueries = 8;

        // 33DB4D5B-1FF7-401C-9657-7441C03DD766, as ToUUID makes it bytes.
        private static byte[] HostBridge() => new byte[] { 0x5B, 0x4D, 0xDB, 0x33, 0xF7, 0x1F, 0x1C, 0x40, 0x96, 0x57, 0x74, 0x41, 0xC0, 0x3D, 0xD7, 0x66 };

        /// <summary>What the firmware handed over; 0 when it keeps everything, or has no <c>_OSC</c>.</summary>
        public static uint Take(DeviceReader reader, AmlNode bridge)
        {
            var control = Wanted;
            for (var i = 0; ; i++)
            {
                if (i == MostQueries || !TryAsk(reader, bridge, Query, control, out var offered) || (offered & Capability) == 0)
                    return 0;
                if (offered == control)
                    break;
                control = offered;
            }

            return TryAsk(reader, bridge, 0, control, out var given) ? given : 0;
        }

        private static bool TryAsk(DeviceReader reader, AmlNode bridge, uint query, uint control, out uint given)
        {
            given = 0;
            var words = new byte[Words * sizeof(uint)];
            Write(words, 0, query);
            Write(words, 1, Supported);
            Write(words, 2, control);
            var answer = reader.Evaluate(bridge, "_OSC", new AmlBuffer(HostBridge()), new AmlInteger(Revision), new AmlInteger(Words), new AmlBuffer(words));
            if (!(answer is AmlBuffer { Data: var data }) || data.Length < words.Length || (AmlTables.ReadUInt32(data, 0) & Failed) != 0)
                return false;
            given = AmlTables.ReadUInt32(data, 2 * sizeof(uint)) & control;
            return true;
        }

        private static void Write(byte[] words, int index, uint value)
        {
            for (var i = 0; i < sizeof(uint); i++)
                words[index * sizeof(uint) + i] = (byte)(value >> (8 * i));
        }
    }
}
