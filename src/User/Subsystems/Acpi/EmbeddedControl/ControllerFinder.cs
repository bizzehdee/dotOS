#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.EmbeddedControl
{
    /// <summary>
    /// Finds the Embedded Controller (#64): the first present device that has its id and two ports, or else what the ECDT
    /// says. The namespace comes first because firmware's ECDT is wrong more often.
    /// </summary>
    internal sealed class ControllerFinder
    {
        private const string Id = "PNP0C09";
        private const ulong CompressedId = 0x090C_D041;     // the same, as EISAID makes it an integer
        private const ulong Present = 1;

        // Resource descriptors (ACPI 6.x, "Resource Data Types for ACPI").
        private const byte PortDescriptor = 0x47;
        private const byte FixedPortDescriptor = 0x4B;
        private const byte LargeDescriptor = 0x80;
        private const byte EndTagType = 0x78;

        // The ECDT (ACPI 6.x, "Embedded Controller Boot Resources Table"): two generic addresses, a UID, a GPE, a path.
        private const int EcdtControl = 36;
        private const int EcdtData = 48;
        private const int EcdtPath = 65;
        private const int AddressInGeneric = 4;

        private readonly AmlInterpreter _interpreter;
        private readonly Action<string> _log;

        public ControllerFinder(AmlInterpreter interpreter, Action<string> log)
        {
            _interpreter = interpreter;
            _log = log;
        }

        /// <param name="ecdt">The ECDT table; null when the machine has none.</param>
        public ControllerLocation? Find(byte[]? ecdt)
        {
            ControllerLocation? found = null;
            var isRefused = false;
            var pending = new List<AmlNode> { _interpreter.Names.Root };
            // From the first to the last, level by level.
            for (var at = 0; at < pending.Count; at++)
            {
                var node = pending[at];
                for (var i = 0; i < node.ChildCount; i++)
                {
                    if (node.Child(i).AliasOf == null && node.Child(i).Object is AmlScopeObject)
                        pending.Add(node.Child(i));
                }

                if (node.Type != AmlType.Device || !IsController(node) || !IsPresent(node))
                    continue;
                if (found != null)
                {
                    _log("a second embedded controller, " + node + ", is not used");
                    continue;
                }

                if (NeedsGlobalLock(node))
                    isRefused = true;
                else
                    found = FromResources(node);
            }

            return found ?? (isRefused || ecdt == null ? null : FromTable(ecdt));
        }

        private bool IsController(AmlNode node)
        {
            foreach (var name in new[] { "_HID", "_CID" })
            {
                var value = Evaluate(node, name);
                if (IsId(value))
                    return true;
                if (!(value is AmlPackage package))
                    continue;
                foreach (var element in package.Elements)
                {
                    if (IsId(element))
                        return true;
                }
            }

            return false;
        }

        private static bool IsId(AmlObject? value) =>
            value is AmlInteger number ? number.Value == CompressedId : value is AmlString text && text.ToString() == Id;

        // Where _STA fails the device counts as present: its registers tell.
        private bool IsPresent(AmlNode node) => !(Evaluate(node, "_STA") is AmlInteger status) || (status.Value & Present) != 0;

        // The firmware's own code uses such a controller too, under a lock in memory that is not shared with it here yet (#66).
        private bool NeedsGlobalLock(AmlNode node)
        {
            // One that cannot be read counts as a yes.
            if (node.Find("_GLK") == null || Evaluate(node, "_GLK") is AmlInteger { Value: 0 })
                return false;
            _log("the embedded controller " + node + " is not used: it needs the firmware's global lock");
            return true;
        }

        private ControllerLocation? FromResources(AmlNode node)
        {
            if (Evaluate(node, "_CRS") is AmlBuffer { Data: var data } && TryPorts(data, out var first, out var second))
                return new ControllerLocation(node, AmlSpace.SystemIo, first, AmlSpace.SystemIo, second);
            _log("the embedded controller " + node + " has no two ports");
            return null;
        }

        // The first two port descriptors: the data register, then the command/status register.
        private static bool TryPorts(byte[] data, out ulong first, out ulong second)
        {
            first = 0;
            second = 0;
            var found = 0;
            for (var at = 0; at < data.Length && found < 2;)
            {
                var tag = data[at];
                int length;
                if ((tag & LargeDescriptor) == 0)
                {
                    if ((tag & EndTagType) == EndTagType)
                        break;
                    length = 1 + (tag & 0x07);
                }
                else
                {
                    if (at + 2 >= data.Length)
                        break;
                    length = 3 + (data[at + 1] | data[at + 2] << 8);
                }

                if (length > data.Length - at)
                    break;
                if (tag == PortDescriptor || tag == FixedPortDescriptor)
                {
                    var place = tag == PortDescriptor ? at + 2 : at + 1;
                    var port = (ulong)(data[place] | data[place + 1] << 8);
                    if (found++ == 0)
                        first = port;
                    else
                        second = port;
                }

                at += length;
            }

            return found == 2;
        }

        private ControllerLocation? FromTable(byte[] table)
        {
            if (table.Length < EcdtPath || !TryAddress(table, EcdtControl, out var controlSpace, out var control)
                || !TryAddress(table, EcdtData, out var dataSpace, out var data))
            {
                _log("the ECDT table is not valid");
                return null;
            }

            var end = EcdtPath;
            while (end < table.Length && table[end] != 0)
                end++;
            var path = new char[end - EcdtPath];
            for (var i = 0; i < path.Length; i++)
                path[i] = (char)table[EcdtPath + i];
            var node = path.Length == 0 ? null : _interpreter.Find(new string(path));
            if (node != null && (!IsPresent(node) || NeedsGlobalLock(node)))
                return null;
            return new ControllerLocation(node, dataSpace, data, controlSpace, control);
        }

        private static bool TryAddress(byte[] table, int at, out AmlSpace space, out ulong address)
        {
            space = (AmlSpace)table[at];
            address = AmlTables.ReadUInt32(table, at + AddressInGeneric) | (ulong)AmlTables.ReadUInt32(table, at + AddressInGeneric + 4) << 32;
            return address != 0 && space is (AmlSpace.SystemMemory or AmlSpace.SystemIo);
        }

        // Null when the device has no such object, or when it fails.
        private AmlObject? Evaluate(AmlNode node, string name)
        {
            var child = node.Find(name);
            return child == null ? null : _interpreter.Evaluate(child).Value;
        }
    }
}
