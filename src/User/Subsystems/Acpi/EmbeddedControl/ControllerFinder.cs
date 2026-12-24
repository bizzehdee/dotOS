#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;

namespace DotKernel.AcpiSubsystem.EmbeddedControl
{
    /// <summary>
    /// Finds the Embedded Controller (#64): the first present device that has its id and two ports, or else what the ECDT
    /// says. The namespace comes first because firmware's ECDT is wrong more often.
    /// </summary>
    internal sealed class ControllerFinder
    {
        private const string Id = "PNP0C09";

        // The ECDT (ACPI 6.x, "Embedded Controller Boot Resources Table"): two generic addresses, a UID, a GPE, a path.
        private const int EcdtControl = 36;
        private const int EcdtData = 48;
        private const int EcdtEvent = 64;
        private const int EcdtPath = 65;
        private const int AddressInGeneric = 4;

        private readonly AmlInterpreter _interpreter;
        private readonly DeviceReader _reader;
        private readonly Action<string> _log;

        public ControllerFinder(AmlInterpreter interpreter, Action<string> log)
        {
            _interpreter = interpreter;
            _reader = new DeviceReader(interpreter);
            _log = log;
        }

        /// <param name="ecdt">The ECDT table; null when the machine has none.</param>
        public ControllerLocation? Find(byte[]? ecdt)
        {
            ControllerLocation? found = null;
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

                if (node.Type != AmlType.Device || !_reader.Ids(node).Contains(Id) || !IsPresent(node))
                    continue;
                if (found != null)
                {
                    _log("a second embedded controller, " + node + ", is not used");
                    continue;
                }

                found = FromResources(node);
            }

            return found ?? (ecdt == null ? null : FromTable(ecdt));
        }

        // Where _STA fails the device counts as present: its registers tell.
        private bool IsPresent(AmlNode node) => (_reader.Status(node, failed: DeviceReader.Present) & DeviceReader.Present) != 0;

        // The firmware's own code uses such a controller too. A _GLK that cannot be read counts as a yes.
        private bool NeedsLock(AmlNode node) => node.Find("_GLK") != null && !(_reader.Evaluate(node, "_GLK") is AmlInteger { Value: 0 });

        // An event of a block of its own, which is a package, is not one that is handled.
        private int? EventOf(AmlNode node) => _reader.Evaluate(node, "_GPE") is AmlInteger { Value: <= byte.MaxValue } number ? (int)number.Value : null;

        private ControllerLocation? FromResources(AmlNode node)
        {
            // The data register, then the command/status register.
            var ports = _reader.Resources(node).Ports;
            if (ports.Count >= 2)
                return new ControllerLocation(node, AmlSpace.SystemIo, ports[0].First, AmlSpace.SystemIo, ports[1].First, EventOf(node), NeedsLock(node));
            _log("the embedded controller " + node + " has no two ports");
            return null;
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
            if (node != null && !IsPresent(node))
                return null;
            return new ControllerLocation(node, dataSpace, data, controlSpace, control, table[EcdtEvent], node != null && NeedsLock(node));
        }

        private static bool TryAddress(byte[] table, int at, out AmlSpace space, out ulong address)
        {
            space = (AmlSpace)table[at];
            address = AmlTables.ReadUInt32(table, at + AddressInGeneric) | (ulong)AmlTables.ReadUInt32(table, at + AddressInGeneric + 4) << 32;
            return address != 0 && space is (AmlSpace.SystemMemory or AmlSpace.SystemIo);
        }
    }
}
