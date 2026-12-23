#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>Where a PCI device's interrupt pin (0 for INTA) arrives (#65).</summary>
    internal readonly struct PciRoute
    {
        public PciRoute(uint bus, uint device, uint pin, Interrupt interrupt)
        {
            Bus = bus;
            Device = device;
            Pin = pin;
            Interrupt = interrupt;
        }

        public uint Bus { get; }

        public uint Device { get; }

        public uint Pin { get; }

        public Interrupt Interrupt { get; }
    }

    /// <summary>
    /// Reads the <c>_PRT</c> of a host bridge and of the bridges below it (#65; ACPI 6.x, "_PRT"). A route names a line, or an interrupt
    /// link device, which chooses among the lines of its <c>_PRS</c> and is set to the last of them when the firmware left it
    /// without one.
    /// </summary>
    internal sealed class PciRoutes
    {
        /// <summary>More than any bridge with sense has: 32 devices with four pins, on several buses.</summary>
        public const int MostRoutes = 1024;

        private const int EntryElements = 4;
        private const uint MostDevice = 31;
        private const uint MostPin = 3;

        private readonly AmlInterpreter _interpreter;
        private readonly DeviceReader _reader;
        private readonly IsaInterrupts _isa;
        private readonly bool _isActiveLow;
        private readonly Action<string> _log;
        private readonly List<AmlNode> _links = new List<AmlNode>();
        private readonly List<List<Interrupt>> _linkLines = new List<List<Interrupt>>();

        /// <param name="isActiveLow">How the machine's interrupt controller sees a PCI pin whose route names a line only.</param>
        public PciRoutes(AmlInterpreter interpreter, DeviceReader reader, IsaInterrupts isa, bool isActiveLow, Action<string> log)
        {
            _interpreter = interpreter;
            _reader = reader;
            _isa = isa;
            _isActiveLow = isActiveLow;
            _log = log;
        }

        public List<PciRoute> Read(AmlNode bridge)
        {
            var routes = new List<PciRoute>();
            var pending = new List<AmlNode> { bridge };
            for (var at = 0; at < pending.Count; at++)
            {
                var node = pending[at];
                if (node.Find("_PRT") != null)
                    Add(routes, node);
                for (var i = 0; i < node.ChildCount; i++)
                {
                    if (node.Child(i).AliasOf == null && node.Child(i).Type == AmlType.Device)
                        pending.Add(node.Child(i));
                }
            }

            return routes;
        }

        private void Add(List<PciRoute> routes, AmlNode node)
        {
            if (!(_reader.Evaluate(node, "_PRT") is AmlPackage table) || !_interpreter.TryFindBus(node, out var bus))
            {
                _log("the interrupt routes of " + node + " cannot be read");
                return;
            }

            for (var i = 0; i < table.Elements.Length && routes.Count < MostRoutes; i++)
            {
                if (!(_interpreter.Element(table, i).Value is AmlPackage { Elements: { Length: EntryElements } } entry)
                    || !(entry.Elements[0] is AmlInteger address) || !(entry.Elements[1] is AmlInteger pin) || !(entry.Elements[3] is AmlInteger index)
                    || address.Value >> 16 > MostDevice || pin.Value > MostPin)
                    continue;
                if (TryResolve(entry, index.Value, out var interrupt))
                    routes.Add(new PciRoute((uint)bus, (uint)(address.Value >> 16), (uint)pin.Value, interrupt));
            }
        }

        // The third element is 0 when the fourth is the line; otherwise it is the link, and the fourth says which of its interrupts.
        private bool TryResolve(AmlPackage entry, ulong index, out Interrupt interrupt)
        {
            interrupt = default;
            var source = _interpreter.Element(entry, 2).Value;
            if (source is AmlInteger { Value: 0 })
            {
                interrupt = new Interrupt((uint)index, isLevel: true, _isActiveLow, isShared: true, isIsa: false);
                return index <= uint.MaxValue;
            }

            var link = source is AmlNodeReference reference ? reference.Node : source is AmlString name ? _interpreter.Find(name.ToString()) : null;
            if (link == null)
                return false;
            var known = _links.IndexOf(link);
            if (known < 0)
            {
                known = _links.Count;
                _links.Add(link);
                _linkLines.Add(ReadLink(link));
            }

            var lines = _linkLines[known];
            if (index >= (ulong)lines.Count)
                return false;
            interrupt = _isa.Map(lines[(int)index]);
            return true;
        }

        private List<Interrupt> ReadLink(AmlNode link)
        {
            var current = Set(_reader.Resources(link).Interrupts);
            if (current.Count != 0 && (_reader.Status(link) & DeviceReader.Enabled) != 0)
                return current;
            var possible = Set(_reader.Resources(link, "_PRS").Interrupts);
            if (possible.Count == 0 || link.Find("_SRS") == null)
                return current;
            var chosen = possible[possible.Count - 1];
            _reader.Evaluate(link, "_SRS", new AmlBuffer(Resources.Template(chosen)));
            current = Set(_reader.Resources(link).Interrupts);
            _log("set the interrupt link " + link + " to line " + chosen.Line);
            // Firmware that does not say what it was just told is taken to have done it.
            return current.Count != 0 ? current : new List<Interrupt> { chosen };
        }

        // Line 0 is a link without a line.
        private static List<Interrupt> Set(List<Interrupt> interrupts)
        {
            var set = new List<Interrupt>();
            foreach (var interrupt in interrupts)
            {
                if (interrupt.Line != 0)
                    set.Add(interrupt);
            }

            return set;
        }
    }
}
