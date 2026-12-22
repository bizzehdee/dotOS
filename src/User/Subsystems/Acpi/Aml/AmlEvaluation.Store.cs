#nullable enable
using System;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>References, reading a name's value, and storing with the conversions the target asks for.</summary>
    internal sealed partial class AmlEvaluation
    {
        // How many references are followed to an object; more can only be a circle.
        private const int MaxFollowed = 32;

        /// <summary>The value of the object <paramref name="node"/> names: a field is read, and what has no value gives a reference to its name.</summary>
        internal AmlObject? Read(AmlNode node)
        {
            switch (node.Object)
            {
                case null:
                    return Fail(AmlError.Uninitialized);
                case AmlInteger or AmlString or AmlBuffer or AmlPackage or AmlReference:
                    return node.Object;
                case AmlField field:
                    return ReadField(field);
                default:
                    return new AmlNodeReference(node);
            }
        }

        // The value a reference leads to, one step on.
        private AmlObject? Value(AmlObject target)
        {
            switch (target)
            {
                case AmlNodeReference named:
                    return Read(named.Node);
                case AmlSlotReference held:
                    var end = Through(held);
                    return end is AmlSlotReference last ? last.Slot.Value ?? Fail(AmlError.Uninitialized) : end == null ? null : Value(end);
                case AmlIndexReference indexed:
                    return Indexed(indexed);
                default:
                    return Fail(AmlError.OperandType);
            }
        }

        // An argument given by RefOf stands for what it refers to, when it is read and when it is stored to. The reference at
        // the end: to a name, or to a local or argument with a value of its own.
        private AmlObject? Through(AmlSlotReference reference)
        {
            for (var i = 0; i < MaxFollowed; i++)
            {
                if (!reference.Slot.IsArgument || !(reference.Slot.Value is AmlNodeReference or AmlSlotReference))
                    return reference;
                if (!(reference.Slot.Value is AmlSlotReference next))
                    return reference.Slot.Value;
                reference = next;
            }

            return Fail(AmlError.OperandValue);
        }

        private AmlObject? Indexed(AmlIndexReference reference)
        {
            switch (reference.Container)
            {
                case AmlPackage package:
                    return Element(package, reference.Index);
                case AmlBuffer buffer when reference.Index < buffer.Data.Length:
                    return new AmlInteger(buffer.Data[reference.Index]);
                case AmlString text when reference.Index < text.Data.Length:
                    return new AmlInteger(text.Data[reference.Index]);
                default:
                    // It became shorter since Index ran.
                    return Fail(AmlError.BufferLimit);
            }
        }

        /// <summary>An element, its name looked up if that is what it is.</summary>
        internal AmlObject? Element(AmlPackage package, int index)
        {
            var element = package.Elements[index];
            if (!(element is AmlNamedElement named))
                return element ?? Fail(AmlError.Uninitialized);
            var node = _names.Find(named.Path, named.Scope);
            if (node == null)
                return Fail(AmlError.NotFound);
            var value = Read(node);
            if (value is AmlInteger or AmlString or AmlBuffer or AmlPackage or AmlNodeReference && !(node.Object is AmlField))
                package.Elements[index] = value;
            return value;
        }

        // The object at the end of a chain of references, without reading fields: for SizeOf and ObjectType.
        private AmlObject? Base(AmlObject? value)
        {
            for (var i = 0; i < MaxFollowed; i++)
            {
                switch (value)
                {
                    case AmlNodeReference named:
                        value = named.Node.Object;
                        break;
                    case AmlSlotReference held:
                        value = held.Slot.Value;
                        break;
                    case AmlIndexReference { Container: AmlPackage package } indexed:
                        value = package.Elements[indexed.Index];
                        break;
                    case AmlNamedElement named:
                        value = _names.Find(named.Path, named.Scope)?.Object;
                        break;
                    default:
                        return value;
                }
            }

            return null;
        }

        // A SuperName, as a reference to what it names: a name, a local, an argument, Debug, or what RefOf, DerefOf or Index give.
        private AmlObject? SuperName(AmlFrame frame, bool mayBeMissing = false)
        {
            if (_nesting == AmlLimits.Nesting)
                return Fail(AmlError.Nesting);
            _nesting++;
            var name = SuperNameHere(frame, mayBeMissing);
            _nesting--;
            return name;
        }

        private AmlObject? SuperNameHere(AmlFrame frame, bool mayBeMissing)
        {
            if (frame.Position < frame.End && AmlPath.IsStart(frame.Code[frame.Position]))
            {
                var path = Path(frame);
                if (path == null)
                    return null;
                var node = _names.Find(path, frame.Scope);
                return node != null ? new AmlNodeReference(node) : mayBeMissing ? AmlNothing.Instance : Fail(AmlError.NotFound);
            }

            if (!TryOpcode(frame, out var opcode))
                return null;
            if (opcode >= AmlOp.Local0 && opcode <= AmlOp.Arg6)
                return new AmlSlotReference(Slot(frame, opcode));
            switch (opcode)
            {
                case AmlOp.Debug:
                    return AmlDebug.Instance;
                case AmlOp.RefOf:
                    return SuperName(frame);
                case AmlOp.Index:
                    return Index(frame);
                case AmlOp.DerefOf:
                    var operand = Operand(frame);
                    if (operand is AmlString text)
                        operand = Named(text, frame.Scope);
                    // Where the reference leads: through an element that holds a reference itself.
                    if (operand is AmlIndexReference { Container: AmlPackage package } indexed
                        && package.Elements[indexed.Index] is AmlReference or AmlNamedElement)
                        operand = Element(package, indexed.Index);
                    return operand == null || operand is AmlReference ? operand : Fail(AmlError.OperandType);
                default:
                    return Fail(AmlError.BadOpcode);
            }
        }

        // A name written in a string.
        private AmlObject? Named(AmlString text, AmlNode scope)
        {
            var path = AmlPath.Parse(text.ToString());
            if (path == null)
                return Fail(AmlError.BadName);
            var node = _names.Find(path, scope);
            return node == null ? Fail(AmlError.NotFound) : new AmlNodeReference(node);
        }

        private AmlObject? Dereference(AmlFrame frame)
        {
            var operand = Operand(frame);
            if (operand is AmlString text)
                operand = Named(text, frame.Scope);
            return operand == null ? null : operand is AmlReference ? Value(operand) : Fail(AmlError.OperandType);
        }

        private AmlObject? ConditionalReference(AmlFrame frame)
        {
            var name = SuperName(frame, mayBeMissing: true);
            if (name == null || !TryTarget(frame, out var target))
                return null;
            if (name is AmlNothing)
                return AmlInteger.Zero;
            return Store(name, target) ? Truth(true) : null;
        }

        // A Target: null in `target` for none, which is one zero byte.
        private bool TryTarget(AmlFrame frame, out AmlObject? target)
        {
            target = null;
            if (frame.Position < frame.End && frame.Code[frame.Position] == AmlOp.NullName)
            {
                frame.Position++;
                return true;
            }

            target = SuperName(frame);
            return target != null;
        }

        private AmlObject? StoreTerm(AmlFrame frame)
        {
            var value = Operand(frame);
            return value != null && TryTarget(frame, out var target) && Store(value, target) ? value : null;
        }

        private AmlObject? CopyTerm(AmlFrame frame)
        {
            var value = Operand(frame);
            var target = value == null ? null : SuperName(frame);
            if (target == null)
                return null;
            // CopyObject gives the name the value's type, whatever it had; only a field stays one.
            return Store(value!, target, convert: false, isCopy: true) ? value : null;
        }

        private bool Store(AmlObject value, AmlObject? target, bool convert = true, bool isCopy = false)
        {
            switch (target)
            {
                case null:
                    return true;
                case AmlDebug:
                    _host.DebugOutput(Describe(value));
                    return true;
                case AmlSlotReference held:
                    // An argument that is a reference passes the store on; a local is simply replaced.
                    var end = Through(held);
                    if (end is AmlNodeReference beyond)
                        return StoreNode(value, beyond.Node, convert: false, isCopy);
                    if (!(end is AmlSlotReference last))
                        return false;
                    var copy = Copy(value);
                    if (copy != null)
                        last.Slot.Value = copy;
                    return copy != null;
                case AmlIndexReference indexed:
                    return StoreElement(value, indexed);
                case AmlNodeReference named:
                    return StoreNode(value, named.Node, convert, isCopy);
                default:
                    return Fail(AmlError.TargetType) != null;
            }
        }

        private bool StoreNode(AmlObject value, AmlNode node, bool convert, bool isCopy)
        {
            if (node.Object is AmlField field)
                return WriteField(field, value);
            if (isCopy || node.Object == null)
                return Replace(node, value);
            switch (node.Object)
            {
                case AmlInteger or AmlString or AmlBuffer when !convert:
                    return Replace(node, value);
                case AmlInteger:
                    if (!AmlConvert.TryInteger(value, Width, isExplicit: false, out var number))
                        return Fail(AmlError.OperandType) != null;
                    node.Object = Integer(number);
                    return true;
                case AmlString text:
                    var converted = AmlConvert.ToText(value, Width);
                    if (converted == null)
                        return Fail(AmlError.OperandType) != null;
                    text.Data = Part(converted.Data, 0, converted.Data.Length);
                    return true;
                case AmlBuffer buffer:
                    var source = AmlConvert.ToBuffer(value, Width);
                    if (source == null)
                        return Fail(AmlError.OperandType) != null;
                    // A buffer keeps its length, unless it had none: longer data is cut, shorter is followed by zeros.
                    var data = new byte[buffer.Data.Length == 0 ? source.Data.Length : buffer.Data.Length];
                    Array.Copy(source.Data, 0, data, 0, source.Data.Length < data.Length ? source.Data.Length : data.Length);
                    buffer.Data = data;
                    return true;
                case AmlPackage when value is AmlPackage:
                case AmlReference:
                    return Replace(node, value);
                default:
                    return Fail(AmlError.TargetType) != null;
            }
        }

        private bool Replace(AmlNode node, AmlObject value)
        {
            var copy = Copy(value);
            if (copy != null)
                node.Object = copy;
            return copy != null;
        }

        private bool StoreElement(AmlObject value, AmlIndexReference target)
        {
            if (target.Container is AmlPackage package)
            {
                var copy = Copy(value);
                if (copy != null)
                    package.Elements[target.Index] = copy;
                return copy != null;
            }

            var data = target.Container is AmlString text ? text.Data : ((AmlBuffer)target.Container).Data;
            if (target.Index >= data.Length)
                return Fail(AmlError.BufferLimit) != null;
            switch (value)
            {
                case AmlInteger number:
                    data[target.Index] = (byte)number.Value;
                    return true;
                case AmlString source:
                    data[target.Index] = source.Data.Length > 0 ? source.Data[0] : (byte)0;
                    return true;
                case AmlBuffer source when source.Data.Length > 0:
                    data[target.Index] = source.Data[0];
                    return true;
                default:
                    return Fail(AmlError.OperandType) != null;
            }
        }

        /// <summary>A copy that shares nothing that can change; null when it would be too large.</summary>
        private AmlObject? Copy(AmlObject value)
        {
            var left = AmlLimits.CopyBytes;
            return Copy(value, 0, ref left);
        }

        private AmlObject? Copy(AmlObject value, int depth, ref int left)
        {
            switch (value)
            {
                case AmlString text:
                    left -= text.Data.Length;
                    return left < 0 ? Fail(AmlError.TooLarge) : new AmlString(Part(text.Data, 0, text.Data.Length));
                case AmlBuffer buffer:
                    left -= buffer.Data.Length;
                    return left < 0 ? Fail(AmlError.TooLarge) : new AmlBuffer(Part(buffer.Data, 0, buffer.Data.Length));
                case AmlPackage package:
                    left -= package.Elements.Length * AmlLimits.ElementBytes;
                    if (left < 0 || depth == AmlLimits.PackageDepth)
                        return Fail(AmlError.TooLarge);
                    var elements = new AmlObject?[package.Elements.Length];
                    for (var i = 0; i < elements.Length; i++)
                    {
                        var element = package.Elements[i];
                        if (element == null)
                            continue;
                        elements[i] = Copy(element, depth + 1, ref left);
                        if (elements[i] == null)
                            return null;
                    }

                    return new AmlPackage(elements);
                default:
                    return value;
            }
        }

        /// <summary>A value as text, for the log.</summary>
        internal static string Describe(AmlObject? value) => value switch
        {
            null => "nothing",
            AmlInteger integer => "0x" + AmlConvert.ToText(integer, 8),
            AmlString text => "\"" + text + "\"",
            AmlBuffer buffer => "buffer of " + buffer.Data.Length.ToString(),
            AmlPackage package => "package of " + package.Elements.Length.ToString(),
            AmlNodeReference named => named.Node.ToString(),
            _ => AmlConvert.TypeName(value.Type),
        };
    }
}
