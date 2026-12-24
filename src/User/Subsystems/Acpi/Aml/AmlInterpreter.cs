#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>What an evaluation gave: a value, or the error and where it was.</summary>
    internal readonly struct AmlResult
    {
        public AmlResult(AmlError error, string where, AmlObject? value)
        {
            Error = error;
            Where = where;
            Value = value;
        }

        public AmlError Error { get; }

        public string Where { get; }

        /// <summary>Null when it failed; <see cref="AmlNothing"/> from a method that returns nothing.</summary>
        public AmlObject? Value { get; }
    }

    /// <summary>
    /// The AML interpreter (#62): loads tables into a namespace and evaluates what is in it. It makes no system call and
    /// touches no hardware; <see cref="IAmlHost"/> does that. Bytecode that is wrong, or takes too long, fails its own
    /// evaluation and leaves the rest usable.
    /// </summary>
    internal sealed class AmlInterpreter
    {
        /// <summary>
        /// What <c>Revision</c> gives: ACPICA's release date in hexadecimal, as ACPICA does, for the release whose behaviour this
        /// one follows. Firmware that looks at it expects a date.
        /// </summary>
        public const ulong Revision = 0x2026_0930;

        private const ulong StatusPresent = 1 << 0;
        private const ulong StatusFunctioning = 1 << 3;
        private const ulong StatusDefault = 0x0F;

        // What ACPICA 20260930 answers yes to. "Linux" is not here: firmware takes it to mean an interpreter with other bugs.
        private static readonly string[] s_interfaces =
        {
            "Windows 2000", "Windows 2001", "Windows 2001 SP1", "Windows 2001.1", "Windows 2001 SP2", "Windows 2001.1 SP1",
            "Windows 2006", "Windows 2006.1", "Windows 2006 SP1", "Windows 2006 SP2", "Windows 2009", "Windows 2012",
            "Windows 2013", "Windows 2015", "Windows 2016", "Windows 2017", "Windows 2017.2", "Windows 2018", "Windows 2018.2",
            "Windows 2019", "Windows 2020", "Windows 2021", "Windows 2022", "Extended Address Space Descriptor",
        };

        private readonly IAmlHost _host;
        private readonly List<AmlTable> _tables = new List<AmlTable>();

        public AmlInterpreter(IAmlHost host)
        {
            _host = host;
            Names.Root.Add(AmlPath.Segment("_OSI"), new AmlMethod(1, Osi));
        }

        public AmlNamespace Names { get; } = new AmlNamespace();

        /// <summary>4 when the first table, the DSDT, has a revision below 2; otherwise 8.</summary>
        public int IntegerBytes { get; private set; } = sizeof(ulong);

        public int TableCount => _tables.Count;

        /// <summary>
        /// Told of each term that failed, with where it was; whether a method goes on after it. ACPICA's test suite needs that.
        /// The system leaves it null, and a failure ends the method's evaluation.
        /// </summary>
        public Func<AmlError, string, bool>? GoesOnAfter { get; set; }

        /// <summary>
        /// Where the Embedded Controller is (#64), once accesses of its space work. <see cref="Initialize"/> then connects that
        /// space; the root when the controller has no device.
        /// </summary>
        public AmlNode? Controller { get; set; }

        internal AmlMutex GlobalLock => (AmlMutex)Names.Root.Find("_GL_")!.Object!;

        /// <summary>
        /// Loads a DSDT or SSDT, the DSDT first. Parts that fail are left out, each reported to the host; the result is an
        /// error only when the table's own end was not reached.
        /// </summary>
        public AmlResult Load(byte[] data)
        {
            _host.Enter();
            var evaluation = new AmlEvaluation(this, _host);
            var error = TryAdd(data, out var table);
            if (error == AmlError.None)
            {
                evaluation.RunTable(table!, Names.Root);
                error = evaluation.Error;
            }

            evaluation.ReleaseAll();
            _host.Leave();
            return new AmlResult(error, evaluation.Where, null);
        }

        /// <summary>The name <paramref name="path"/> gives, from the root; null when there is none.</summary>
        public AmlNode? Find(string path)
        {
            var parsed = AmlPath.Parse(path);
            return parsed == null ? null : Names.Find(parsed, Names.Root);
        }

        /// <summary>Calls the method, or reads the object, that <paramref name="node"/> names.</summary>
        public AmlResult Evaluate(AmlNode node, params AmlObject[] arguments)
        {
            _host.Enter();
            var evaluation = new AmlEvaluation(this, _host);
            AmlObject? value = null;
            var error = AmlError.None;
            if (node.IsRemoved)
                error = AmlError.NotFound;
            else if (!(node.Object is AmlMethod method))
                value = evaluation.Read(node);
            else if (method.Arguments != arguments.Length)
                error = AmlError.OperandValue;
            else
                value = evaluation.Call(node, method, arguments);
            evaluation.ReleaseAll();
            _host.Leave();
            return new AmlResult(error == AmlError.None ? evaluation.Error : error, evaluation.Where, value);
        }

        public AmlResult Evaluate(string path, params AmlObject[] arguments)
        {
            var node = Find(path);
            return node == null ? new AmlResult(AmlError.NotFound, path, null) : Evaluate(node, arguments);
        }

        /// <summary>The number of the PCI bus behind <paramref name="bridge"/>: a host bridge, or a bridge below one (#65).</summary>
        public bool TryFindBus(AmlNode bridge, out ulong bus)
        {
            _host.Enter();
            var evaluation = new AmlEvaluation(this, _host);
            var isFound = evaluation.TryFindBus(bridge, out bus);
            evaluation.ReleaseAll();
            _host.Leave();
            return isFound;
        }

        /// <summary>The PCI function that <paramref name="node"/> describes (#66), as <see cref="AmlPci.Function"/> makes it.</summary>
        public bool TryFindFunction(AmlNode node, out ulong function)
        {
            _host.Enter();
            var evaluation = new AmlEvaluation(this, _host);
            var isFound = evaluation.TryFindFunction(node, out function);
            evaluation.ReleaseAll();
            _host.Leave();
            return isFound;
        }

        /// <summary>The element, a name in it looked up.</summary>
        public AmlResult Element(AmlPackage package, int index)
        {
            _host.Enter();
            var evaluation = new AmlEvaluation(this, _host);
            var value = evaluation.Element(package, index);
            evaluation.ReleaseAll();
            _host.Leave();
            return new AmlResult(evaluation.Error, evaluation.Where, value);
        }

        /// <summary>
        /// Places the tables' regions, then runs the initialisation methods (ACPI 6.x, "_INI"): the root's, <c>\_SB</c>'s, <c>_REG</c> for PCI configuration space, then each device's that
        /// <c>_STA</c> says is present, from the top down. Under one that is neither present nor working nothing is looked at.
        /// </summary>
        /// <returns>How many devices there are. Each method that fails is reported to the host.</returns>
        public int Initialize()
        {
            var devices = 0;
            var system = Names.Root.Find("_SB_")!;
            PlaceRegions();
            Run(Names.Root);
            Run(system);
            Connect(AmlSpace.PciConfig);
            if (Controller != null)
                Connect(AmlSpace.EmbeddedController);

            // A list rather than recursion, since firmware decides how deep the namespace is.
            var pending = new List<AmlNode>();
            AddChildren(Names.Root, pending);
            while (pending.Count > 0)
            {
                var node = pending[pending.Count - 1];
                pending.RemoveAt(pending.Count - 1);
                if (node.IsRemoved || node.AliasOf != null || !(node.Object is AmlScopeObject))
                    continue;
                if (node.Type is (AmlType.Device or AmlType.Processor or AmlType.ThermalZone) && !Names.IsPredefined(node))
                {
                    devices++;
                    var status = Status(node);
                    if ((status & StatusPresent) != 0)
                        Run(node);
                    else if ((status & StatusFunctioning) == 0)
                        continue;
                }

                AddChildren(node, pending);
            }

            return devices;
        }

        // As ACPICA, so that what a region's place is made from cannot change it later. One that fails is tried again when it is used.
        private void PlaceRegions()
        {
            var pending = new List<AmlNode>();
            AddChildren(Names.Root, pending);
            while (pending.Count > 0)
            {
                var node = pending[pending.Count - 1];
                pending.RemoveAt(pending.Count - 1);
                if (node.IsRemoved || node.AliasOf != null)
                    continue;
                AddChildren(node, pending);
                if (!(node.Object is AmlRegion { Pending: not null } region))
                    continue;
                _host.Enter();
                var evaluation = new AmlEvaluation(this, _host);
                evaluation.TryPlace(region);
                evaluation.ReleaseAll();
                _host.Leave();
                if (evaluation.Error != AmlError.None)
                    _host.LoadProblem(evaluation.Error, evaluation.Where.Length == 0 ? node.ToString() : evaluation.Where);
            }
        }

        /// <summary>
        /// Tells each device that has regions in <paramref name="space"/> that they can be used now, with its <c>_REG</c> (#63). Not
        /// for memory and I/O ports, which are always there.
        /// </summary>
        public void Connect(AmlSpace space)
        {
            var pending = new List<AmlNode>();
            AddChildren(Names.Root, pending);
            while (pending.Count > 0)
            {
                var node = pending[pending.Count - 1];
                pending.RemoveAt(pending.Count - 1);
                if (node.IsRemoved || node.AliasOf != null)
                    continue;
                AddChildren(node, pending);
                var connect = node.Find("_REG");
                // The controller itself may declare no region and still wait to be told, as ACPICA allows for.
                if (connect == null || !(HasRegion(node, space) || (space == AmlSpace.EmbeddedController && node == Controller)))
                    continue;
                var result = Evaluate(connect, new AmlInteger((ulong)space), new AmlInteger(1));
                if (result.Error != AmlError.None)
                    _host.LoadProblem(result.Error, result.Where.Length == 0 ? connect.ToString() : result.Where);
            }
        }

        private static bool HasRegion(AmlNode node, AmlSpace space)
        {
            for (var i = 0; i < node.ChildCount; i++)
            {
                if (node.Child(i).Object is AmlRegion region && region.Table == null && region.Space == space)
                    return true;
            }

            return false;
        }

        internal AmlError TryAdd(byte[] data, out AmlTable? table)
        {
            table = null;
            if (!AmlTables.IsValid(data))
                return AmlError.BadTable;
            table = new AmlTable(data);
            if (_tables.Count == 0 && AmlTables.Revision(data) < 2)
                IntegerBytes = sizeof(uint);
            _tables.Add(table);
            return AmlError.None;
        }

        internal AmlTable? TableLoadedInto(AmlNode node)
        {
            for (var i = _tables.Count - 1; i >= 0; i--)
            {
                if (_tables[i].LoadedInto == node)
                    return _tables[i];
            }

            return null;
        }

        internal void Remove(AmlTable table)
        {
            for (var i = table.Nodes.Count - 1; i >= 0; i--)
                table.Nodes[i].Remove();
            _tables.Remove(table);
        }

        // From the last to the first, so that the first is taken off the list first.
        private static void AddChildren(AmlNode node, List<AmlNode> pending)
        {
            for (var i = node.ChildCount - 1; i >= 0; i--)
                pending.Add(node.Child(i));
        }

        private ulong Status(AmlNode node)
        {
            var status = node.Find("_STA");
            if (status == null)
                return StatusDefault;
            var result = Evaluate(status);
            if (result.Error == AmlError.None && AmlConvert.TryInteger(result.Value!, IntegerBytes, isExplicit: false, out var flags))
                return flags;
            _host.LoadProblem(result.Error == AmlError.None ? AmlError.OperandType : result.Error, result.Where.Length == 0 ? status.ToString() : result.Where);
            return 0;
        }

        private void Run(AmlNode node)
        {
            var initialize = node.Find("_INI");
            if (initialize == null)
                return;
            var result = Evaluate(initialize);
            if (result.Error == AmlError.None)
                return;
            _host.LoadProblem(result.Error, result.Where.Length == 0 ? initialize.ToString() : result.Where);
        }

        private AmlObject? Osi(AmlObject[] arguments)
        {
            if (!(arguments[0] is AmlString asked))
                return null;
            var name = asked.ToString();
            foreach (var known in s_interfaces)
            {
                if (known == name)
                    return new AmlInteger(IntegerBytes == sizeof(ulong) ? ulong.MaxValue : uint.MaxValue);
            }

            return AmlInteger.Zero;
        }
    }
}
