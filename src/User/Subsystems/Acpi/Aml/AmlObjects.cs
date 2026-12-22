#nullable enable
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>The object types, with the numbers <c>ObjectType</c> returns.</summary>
    internal enum AmlType
    {
        Uninitialized = 0,
        Integer = 1,
        String = 2,
        Buffer = 3,
        Package = 4,
        FieldUnit = 5,
        Device = 6,
        Event = 7,
        Method = 8,
        Mutex = 9,
        Region = 10,
        PowerResource = 11,
        Processor = 12,
        ThermalZone = 13,
        BufferField = 14,
        Debug = 16,
        Reference = 20,
        Scope = 27,             // a predefined scope such as \_SB, which reports itself as a device
    }

    /// <summary>A value or a named object. Integers never change; strings, buffers and packages do, in place, through references.</summary>
    internal abstract class AmlObject
    {
        public abstract AmlType Type { get; }
    }

    internal sealed class AmlInteger : AmlObject
    {
        public static readonly AmlInteger Zero = new AmlInteger(0);

        public AmlInteger(ulong value) => Value = value;

        public override AmlType Type => AmlType.Integer;

        public ulong Value { get; }
    }

    /// <summary>A string: its bytes without a terminator.</summary>
    internal sealed class AmlString : AmlObject
    {
        public AmlString(byte[] data) => Data = data;

        public AmlString(string text)
        {
            Data = new byte[text.Length];
            for (var i = 0; i < text.Length; i++)
                Data[i] = (byte)text[i];
        }

        public override AmlType Type => AmlType.String;

        public byte[] Data { get; set; }

        public override string ToString()
        {
            var text = new char[Data.Length];
            for (var i = 0; i < text.Length; i++)
                text[i] = (char)Data[i];
            return new string(text);
        }
    }

    internal sealed class AmlBuffer : AmlObject
    {
        public AmlBuffer(byte[] data) => Data = data;

        public override AmlType Type => AmlType.Buffer;

        public byte[] Data { get; set; }
    }

    /// <summary>A package; an element nothing was stored in is null.</summary>
    internal sealed class AmlPackage : AmlObject
    {
        public AmlPackage(AmlObject?[] elements) => Elements = elements;

        public override AmlType Type => AmlType.Package;

        public AmlObject?[] Elements { get; }
    }

    /// <summary>A name in a package, looked up when the element is used, since tables name objects that come later.</summary>
    internal sealed class AmlNamedElement : AmlObject
    {
        public AmlNamedElement(AmlPath path, AmlNode scope)
        {
            Path = path;
            Scope = scope;
        }

        public override AmlType Type => AmlType.Reference;

        public AmlPath Path { get; }

        public AmlNode Scope { get; }
    }

    /// <summary>A reference: to a named object, to a method's local or argument, or to an element.</summary>
    internal abstract class AmlReference : AmlObject
    {
        public override AmlType Type => AmlType.Reference;
    }

    internal sealed class AmlNodeReference : AmlReference
    {
        public AmlNodeReference(AmlNode node, bool isObject = false)
        {
            Node = node;
            IsObject = isObject;
        }

        public AmlNode Node { get; }

        /// <summary>
        /// It stands for the object itself, such as a device given by its name, which has no value of its own. Unlike what
        /// <c>RefOf</c> gives, it does not pass on a store to the argument that holds it.
        /// </summary>
        public bool IsObject { get; }
    }

    internal sealed class AmlSlotReference : AmlReference
    {
        public AmlSlotReference(AmlSlot slot, bool isReferenceTo = false)
        {
            Slot = slot;
            IsReferenceTo = isReferenceTo;
        }

        public AmlSlot Slot { get; }

        /// <summary>From <c>RefOf</c>: a store goes to the slot itself, even to an argument that holds a reference.</summary>
        public bool IsReferenceTo { get; }
    }

    /// <summary>What <c>Index</c> makes: an element of a package, or a byte of a buffer or string.</summary>
    internal sealed class AmlIndexReference : AmlReference
    {
        public AmlIndexReference(AmlObject container, int index)
        {
            Container = container;
            Index = index;
        }

        public AmlObject Container { get; }

        public int Index { get; }
    }

    /// <summary>A method's local or argument.</summary>
    internal sealed class AmlSlot
    {
        public AmlSlot(bool isArgument) => IsArgument = isArgument;

        public bool IsArgument { get; }

        public AmlObject? Value { get; set; }
    }

    /// <summary>A term without a value.</summary>
    internal sealed class AmlNothing : AmlObject
    {
        public static readonly AmlNothing Instance = new AmlNothing();

        public override AmlType Type => AmlType.Uninitialized;
    }

    internal sealed class AmlDebug : AmlObject
    {
        public static readonly AmlDebug Instance = new AmlDebug();

        public override AmlType Type => AmlType.Debug;
    }

    /// <summary>A device, thermal zone, processor, power resource or predefined scope: named objects that hold others.</summary>
    internal sealed class AmlScopeObject : AmlObject
    {
        public AmlScopeObject(AmlType type, uint first = 0, uint second = 0, uint third = 0)
        {
            Type = type;
            First = first;
            Second = second;
            Third = third;
        }

        public override AmlType Type { get; }

        /// <summary>A processor's id, or a power resource's system level.</summary>
        public uint First { get; }

        /// <summary>A processor's register block, or a power resource's order.</summary>
        public uint Second { get; }

        /// <summary>The length of a processor's register block.</summary>
        public uint Third { get; }
    }

    internal sealed class AmlMethod : AmlObject
    {
        public AmlMethod(byte[] code, int start, int end, int arguments, bool serialized, int syncLevel)
        {
            Code = code;
            Start = start;
            End = end;
            Arguments = arguments;
            IsSerialized = serialized;
            Mutex = new AmlMutex(syncLevel);
        }

        /// <summary>A method the interpreter provides itself, such as <c>\_OSI</c>.</summary>
        public AmlMethod(int arguments, System.Func<AmlObject[], AmlObject?> native)
            : this(new byte[0], 0, 0, arguments, false, 0) => Native = native;

        public override AmlType Type => AmlType.Method;

        public byte[] Code { get; }

        public int Start { get; }

        public int End { get; }

        public int Arguments { get; }

        /// <summary>One evaluation at a time runs it.</summary>
        public bool IsSerialized { get; private set; }

        /// <summary>It is serialized only because two at once clashed over a name it makes, so its sync level means nothing.</summary>
        public bool IgnoresLevel { get; private set; }

        /// <summary>What a serialized method holds while it runs.</summary>
        public AmlMutex Mutex { get; }

        public System.Func<AmlObject[], AmlObject?>? Native { get; }

        /// <summary>Serializes a method that is not, as ACPICA does.</summary>
        public void MakeTurns()
        {
            IgnoresLevel |= !IsSerialized;
            IsSerialized = true;
        }
    }

    internal sealed class AmlMutex : AmlObject
    {
        public AmlMutex(int syncLevel) => SyncLevel = syncLevel;

        public override AmlType Type => AmlType.Mutex;

        public int SyncLevel { get; }

        public AmlEvaluation? Owner { get; set; }

        public int Depth { get; set; }

        /// <summary>The owner's sync level before it took this one.</summary>
        public int PreviousLevel { get; set; }
    }

    internal sealed class AmlEvent : AmlObject
    {
        public override AmlType Type => AmlType.Event;

        public uint Count { get; set; }
    }

    /// <summary>The address spaces a region can be in (ACPI 6.x, OperationRegion).</summary>
    internal enum AmlSpace : byte
    {
        SystemMemory = 0,
        SystemIo = 1,
        PciConfig = 2,
        EmbeddedController = 3,
        SmBus = 4,
        Cmos = 5,
        PciBar = 6,
        Ipmi = 7,
        Gpio = 8,
        GenericSerialBus = 9,
        PlatformCommunication = 10,
    }

    internal sealed class AmlRegion : AmlObject
    {
        public AmlRegion(AmlSpace space) => Space = space;

        public override AmlType Type => AmlType.Region;

        /// <summary>Its name, under the device it belongs to.</summary>
        public AmlNode? Node { get; set; }

        public AmlSpace Space { get; }

        public ulong Start { get; set; }

        public ulong Length { get; set; }

        /// <summary>For PCI configuration space: the function it is in (<see cref="AmlPci"/>), once <see cref="HasFunction"/> (#63).</summary>
        public ulong Function { get; set; }

        public bool HasFunction { get; set; }

        /// <summary>The code that says where it is, until that first runs.</summary>
        public AmlFrame? Pending { get; set; }

        /// <summary>A <c>DataTableRegion</c>'s table: read here, never written.</summary>
        public byte[]? Table { get; set; }
    }

    /// <summary>A loaded table: it owns the names it created.</summary>
    internal sealed class AmlTable
    {
        public AmlTable(byte[] data) => Data = data;

        public byte[] Data { get; }

        public string Signature => AmlTables.Text(Data, 0, 4);

        public string OemTableId => AmlTables.Text(Data, 16, 8);

        /// <summary>The name <c>Load</c> stored its result to, by which <c>Unload</c> finds the table.</summary>
        public AmlNode? LoadedInto { get; set; }

        public List<AmlNode> Nodes { get; } = new List<AmlNode>();
    }
}
