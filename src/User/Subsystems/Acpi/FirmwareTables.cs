#nullable enable
using System;
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>The kernel's copy of the ACPI tables (#62), each as an array of its own.</summary>
    internal sealed class FirmwareTables
    {
        private const int SignatureLength = 4;
        private const int OemIdOffset = 10;
        private const int OemIdLength = 6;
        private const int OemTableIdOffset = 16;
        private const int OemTableIdLength = 8;

        private readonly byte[]?[] _tables;

        public FirmwareTables(byte[] copy, AcpiTableReader reader)
        {
            EcamWindows = reader.EcamWindows();
            _tables = new byte[]?[reader.Count];
            for (var i = 0; i < _tables.Length; i++)
            {
                if (!reader.TryGet(i, out var offset, out var length))
                    continue;
                var table = new byte[length];
                Array.Copy(copy, offset, table, 0, length);
                _tables[i] = table;
            }
        }

        public int Count => _tables.Length;

        /// <summary>The MCFG's windows on PCI configuration space.</summary>
        public EcamWindow[] EcamWindows { get; }

        /// <summary>Null for an entry that lies outside the copy.</summary>
        public byte[]? Get(int index) => _tables[index];

        public bool Is(int index, string signature) => _tables[index] is byte[] table && AmlTables.Text(table, 0, SignatureLength) == signature;

        /// <summary>The table with this signature and, unless they are empty, these OEM names.</summary>
        public byte[]? Find(string signature, string oemId, string oemTableId)
        {
            for (var i = 0; i < _tables.Length; i++)
            {
                if (_tables[i] is byte[] table && Is(i, signature)
                    && (oemId.Length == 0 || AmlTables.Text(table, OemIdOffset, OemIdLength) == oemId)
                    && (oemTableId.Length == 0 || AmlTables.Text(table, OemTableIdOffset, OemTableIdLength) == oemTableId))
                    return table;
            }

            return null;
        }
    }
}
