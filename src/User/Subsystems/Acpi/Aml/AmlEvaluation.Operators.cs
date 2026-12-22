#nullable enable
using System;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>The operators: arithmetic, logic, conversions, and what works on strings, buffers and packages.</summary>
    internal sealed partial class AmlEvaluation
    {
        private const int BitsPerByte = 8;
        private const byte EndTag = 0x79;
        private const int EndTagBytes = 2;

        private AmlObject? Operator(AmlFrame frame, int opcode)
        {
            switch (opcode)
            {
                case AmlOp.Add:
                case AmlOp.Subtract:
                case AmlOp.Multiply:
                case AmlOp.ShiftLeft:
                case AmlOp.ShiftRight:
                case AmlOp.And:
                case AmlOp.Nand:
                case AmlOp.Or:
                case AmlOp.Nor:
                case AmlOp.Xor:
                case AmlOp.Mod:
                    return Arithmetic(frame, opcode);
                case AmlOp.Divide:
                    return Divide(frame);
                case AmlOp.Increment:
                case AmlOp.Decrement:
                    return Step(frame, opcode == AmlOp.Increment ? 1UL : ulong.MaxValue);
                case AmlOp.Not:
                case AmlOp.FindSetLeftBit:
                case AmlOp.FindSetRightBit:
                case AmlOp.FromBcd:
                case AmlOp.ToBcd:
                    return Unary(frame, opcode);
                case AmlOp.LogicalNot:
                    return TryIntegerOperand(frame, out var negated) ? Truth(negated == 0) : null;
                case AmlOp.LogicalAnd:
                    return TryIntegerOperand(frame, out var a) && TryIntegerOperand(frame, out var b) ? Truth(a != 0 && b != 0) : null;
                case AmlOp.LogicalOr:
                    return TryIntegerOperand(frame, out var c) && TryIntegerOperand(frame, out var d) ? Truth(c != 0 || d != 0) : null;
                case AmlOp.LogicalEqual:
                case AmlOp.LogicalGreater:
                case AmlOp.LogicalLess:
                    return Comparison(frame, opcode);
                case AmlOp.ToInteger:
                case AmlOp.ToBuffer:
                case AmlOp.ToHexString:
                case AmlOp.ToDecimalString:
                    return Conversion(frame, opcode);
                case AmlOp.ToStringOp:
                    return ToText(frame);
                case AmlOp.Concatenate:
                    return Concatenate(frame);
                case AmlOp.ConcatenateTemplate:
                    return ConcatenateTemplate(frame);
                case AmlOp.Mid:
                    return Mid(frame);
                case AmlOp.Match:
                    return Match(frame);
                case AmlOp.Index:
                    return Index(frame);
                case AmlOp.Store:
                    return StoreTerm(frame);
                case AmlOp.CopyObject:
                    return CopyTerm(frame);
                case AmlOp.RefOf:
                    return ReferenceTo(SuperName(frame));
                case AmlOp.CondRefOf:
                    return ConditionalReference(frame);
                case AmlOp.DerefOf:
                    return Dereference(frame);
                case AmlOp.SizeOf:
                    return SizeOf(frame);
                case AmlOp.ObjectType:
                    return ObjectType(frame);
                default:
                    return Fail(AmlError.BadOpcode);
            }
        }

        private AmlObject? Arithmetic(AmlFrame frame, int opcode)
        {
            if (!TryIntegerOperand(frame, out var a) || !TryIntegerOperand(frame, out var b))
                return null;
            var bits = (ulong)(Width * BitsPerByte);
            if (opcode == AmlOp.Mod && b == 0)
                return Fail(AmlError.DivideByZero);
            var result = opcode switch
            {
                AmlOp.Add => unchecked(a + b),
                AmlOp.Subtract => unchecked(a - b),
                AmlOp.Multiply => unchecked(a * b),
                AmlOp.ShiftLeft => b >= bits ? 0 : a << (int)b,
                AmlOp.ShiftRight => b >= bits ? 0 : a >> (int)b,
                AmlOp.And => a & b,
                AmlOp.Nand => ~(a & b),
                AmlOp.Or => a | b,
                AmlOp.Nor => ~(a | b),
                AmlOp.Xor => a ^ b,
                _ => a % b,
            };
            return Deliver(frame, Integer(result));
        }

        private AmlObject? Divide(AmlFrame frame)
        {
            if (!TryIntegerOperand(frame, out var dividend) || !TryIntegerOperand(frame, out var divisor))
                return null;
            // The targets are read before the division, so that a failure leaves nothing half done.
            if (!TryTarget(frame, out var remainder) || !TryTarget(frame, out var quotient))
                return null;
            if (divisor == 0)
                return Fail(AmlError.DivideByZero);
            var result = Integer(dividend / divisor);
            return Store(Integer(dividend % divisor), remainder) && Store(result, quotient) ? result : null;
        }

        // Increment and Decrement: the target is read, then stored to.
        private AmlObject? Step(AmlFrame frame, ulong by)
        {
            var target = SuperName(frame);
            var value = target == null ? null : Value(target);
            // An argument passes the store on, so what it refers to is what is read.
            if (target is AmlSlotReference { IsReferenceTo: false, Slot.IsArgument: true } && value is AmlReference)
                value = Value(value);
            if (value == null)
                return null;
            if (!AmlConvert.TryInteger(value, Width, isExplicit: false, out var number))
                return Fail(AmlError.OperandType);
            var result = Integer(unchecked(number + by));
            return Store(result, target) ? result : null;
        }

        private AmlObject? Unary(AmlFrame frame, int opcode)
        {
            if (!TryIntegerOperand(frame, out var value))
                return null;
            ulong result = 0;
            switch (opcode)
            {
                case AmlOp.Not:
                    result = ~value;
                    break;
                case AmlOp.FindSetLeftBit:
                    for (; value != 0; value >>= 1)
                        result++;
                    break;
                case AmlOp.FindSetRightBit:
                    if (value != 0)
                    {
                        for (result = 1; (value & 1) == 0; value >>= 1)
                            result++;
                    }

                    break;
                case AmlOp.FromBcd:
                    for (ulong place = 1; value != 0; value >>= 4, place *= 10)
                    {
                        if ((value & 0xF) > 9)
                            return Fail(AmlError.NumericOverflow);
                        result += (value & 0xF) * place;
                    }

                    break;
                default:
                    var digit = 0;
                    for (; value != 0 && digit < Width * 2; value /= 10, digit++)
                        result |= value % 10 << (4 * digit);
                    if (value != 0)
                        return Fail(AmlError.NumericOverflow);
                    break;
            }

            return Deliver(frame, Integer(result), convert: !(opcode is AmlOp.FromBcd or AmlOp.ToBcd));
        }

        private AmlObject? Comparison(AmlFrame frame, int opcode)
        {
            var left = Operand(frame);
            var right = left == null ? null : Operand(frame);
            if (right == null)
                return null;
            return TryCompare(left!, right, out var order) ? Truth(opcode switch
            {
                AmlOp.LogicalEqual => order == 0,
                AmlOp.LogicalGreater => order > 0,
                _ => order < 0,
            }) : Fail(AmlError.OperandType);
        }

        // The second operand becomes the first one's type. Strings and buffers compare byte by byte, then by length.
        private bool TryCompare(AmlObject left, AmlObject right, out int order)
        {
            order = 0;
            if (left is AmlInteger number)
            {
                if (!AmlConvert.TryInteger(right, Width, isExplicit: false, out var other))
                    return false;
                order = number.Value == other ? 0 : number.Value > other ? 1 : -1;
                return true;
            }

            var first = left is AmlString text ? text.Data : (left as AmlBuffer)?.Data;
            var second = left is AmlString ? AmlConvert.ToText(right, Width)?.Data : AmlConvert.ToBuffer(right, Width)?.Data;
            if (first == null || second == null)
                return false;
            for (var i = 0; i < first.Length && i < second.Length && order == 0; i++)
                order = first[i] - second[i];
            if (order == 0)
                order = first.Length - second.Length;
            return true;
        }

        private AmlObject? Conversion(AmlFrame frame, int opcode)
        {
            var value = Operand(frame);
            if (value == null)
                return null;
            AmlObject? result;
            if (opcode == AmlOp.ToInteger)
                result = AmlConvert.TryInteger(value, Width, isExplicit: true, out var number) ? Integer(number) : null;
            else
                result = opcode == AmlOp.ToBuffer ? AmlConvert.ToBuffer(value, Width)
                    : opcode == AmlOp.ToHexString ? AmlConvert.ToHexText(value, Width)
                    : AmlConvert.ToDecimalText(value);
            if (result == null)
                return Fail(AmlError.OperandType);
            // The same object comes back when nothing had to change; the result is a new one all the same.
            var fresh = ReferenceEquals(result, value) ? Copy(result) : result;
            return fresh == null ? null : Deliver(frame, fresh, convert: false);
        }

        // ToString: a buffer's bytes up to a terminator, at most `length`.
        private AmlObject? ToText(AmlFrame frame)
        {
            var source = Operand(frame);
            if (source == null || !TryIntegerOperand(frame, out var most))
                return null;
            var data = AmlConvert.ToBuffer(source, Width)?.Data;
            if (data == null)
                return Fail(AmlError.OperandType);
            var length = 0;
            while (length < data.Length && (ulong)length < most && data[length] != 0)
                length++;
            return Deliver(frame, new AmlString(Part(data, 0, length)), convert: false);
        }

        private AmlObject? Concatenate(AmlFrame frame)
        {
            var left = Operand(frame);
            var right = left == null ? null : Operand(frame);
            if (right == null)
                return null;
            left = Described(left!);
            right = Described(right);
            switch (left)
            {
                case AmlInteger number:
                    if (!AmlConvert.TryInteger(right, Width, isExplicit: false, out var other))
                        return Fail(AmlError.OperandType);
                    return Deliver(frame, new AmlBuffer(Joined(AmlConvert.Bytes(number.Value, Width), AmlConvert.Bytes(other, Width))));
                case AmlString text:
                    var more = AmlConvert.ToText(right, Width);
                    return more == null ? Fail(AmlError.OperandType)
                        : text.Data.Length + more.Data.Length > AmlLimits.BufferBytes ? Fail(AmlError.TooLarge)
                        : Deliver(frame, new AmlString(Joined(text.Data, more.Data)));
                default:
                    var bytes = ((AmlBuffer)left).Data;
                    var added = AmlConvert.ToBuffer(right, Width);
                    return added == null ? Fail(AmlError.OperandType)
                        : bytes.Length + added.Data.Length > AmlLimits.BufferBytes ? Fail(AmlError.TooLarge)
                        : Deliver(frame, new AmlBuffer(Joined(bytes, added.Data)));
            }
        }

        // What has no value is concatenated as its type's name.
        private static AmlObject Described(AmlObject value)
        {
            if (value is AmlInteger or AmlString or AmlBuffer)
                return value;
            var type = value is AmlNodeReference named ? named.Node.Type : value.Type;
            return new AmlString("[" + AmlConvert.TypeName(type) + " Object]");
        }

        // Two resource templates become one: the first without its end tag, then the second.
        private AmlObject? ConcatenateTemplate(AmlFrame frame)
        {
            var left = Operand(frame);
            var right = left == null ? null : Operand(frame);
            if (right == null)
                return null;
            if (!(left is AmlBuffer first) || !(right is AmlBuffer second))
                return Fail(AmlError.OperandType);
            if (!TryEndTag(first.Data, out var firstLength) || !TryEndTag(second.Data, out var secondLength))
                return Fail(AmlError.NoEndTag);
            if (firstLength + secondLength + EndTagBytes > AmlLimits.BufferBytes)
                return Fail(AmlError.TooLarge);
            // The checksum stays 0, which means there is none.
            var data = new byte[firstLength + secondLength + EndTagBytes];
            Array.Copy(first.Data, 0, data, 0, firstLength);
            Array.Copy(second.Data, 0, data, firstLength, secondLength);
            data[firstLength + secondLength] = EndTag;
            return Deliver(frame, new AmlBuffer(data));
        }

        /// <summary>Where the end tag of a resource template is, with its checksum byte; an empty buffer counts as one that holds only that.</summary>
        internal static bool TryEndTag(byte[] data, out int at)
        {
            at = 0;
            if (data.Length == 0)
                return true;
            while (at < data.Length)
            {
                var tag = data[at];
                if ((tag & 0x80) == 0)
                {
                    // The types below 4 are reserved: the length may mean nothing either.
                    if (tag >> 3 < 4)
                        return false;
                    if ((tag & 0x78) == (EndTag & 0x78))
                        return at + 1 < data.Length;
                    at += 1 + (tag & 0x07);
                }
                else
                {
                    if (at + 2 >= data.Length)
                        return false;
                    at += 3 + (data[at + 1] | data[at + 2] << 8);
                }
            }

            return false;
        }

        private AmlObject? Mid(AmlFrame frame)
        {
            var source = Operand(frame);
            if (source == null || !TryIntegerOperand(frame, out var index) || !TryIntegerOperand(frame, out var length))
                return null;
            if (source is AmlInteger)
                source = AmlConvert.ToBuffer(source, Width);
            var data = source is AmlString text ? text.Data : (source as AmlBuffer)?.Data;
            if (data == null)
                return Fail(AmlError.OperandType);
            var start = index >= (ulong)data.Length ? data.Length : (int)index;
            var count = length > (ulong)(data.Length - start) ? data.Length - start : (int)length;
            var part = Part(data, start, count);
            return Deliver(frame, source is AmlString ? new AmlString(part) : (AmlObject)new AmlBuffer(part));
        }

        // The first element from `start` on that meets both conditions, or Ones.
        private AmlObject? Match(AmlFrame frame)
        {
            var searched = Operand(frame);
            if (searched == null || !TryBytes(frame, 1, out var firstOperator))
                return null;
            var firstValue = Operand(frame);
            if (firstValue == null || !TryBytes(frame, 1, out var secondOperator))
                return null;
            var secondValue = Operand(frame);
            if (secondValue == null || !TryIntegerOperand(frame, out var start))
                return null;
            const ulong lastOperator = 5;
            if (!(searched is AmlPackage package))
                return Fail(AmlError.OperandType);
            if (firstOperator > lastOperator || secondOperator > lastOperator)
                return Fail(AmlError.OperandValue);
            if (start >= (ulong)package.Elements.Length)
                return Fail(AmlError.PackageLimit);
            for (var i = (int)start; i < package.Elements.Length; i++)
            {
                if (package.Elements[i] == null)
                    continue;
                var element = Element(package, i);
                if (element == null)
                    return null;
                if (Meets(element, firstOperator, firstValue) && Meets(element, secondOperator, secondValue))
                    return new AmlInteger((ulong)i);
            }

            return Integer(ulong.MaxValue);
        }

        // The match value comes first, so that the element takes its type.
        private bool Meets(AmlObject element, ulong condition, AmlObject value)
        {
            if (condition == 0)
                return true;
            if (!TryCompare(value, element, out var order))
                return false;
            return condition switch
            {
                1 => order == 0,
                2 => order >= 0,
                3 => order > 0,
                4 => order <= 0,
                _ => order < 0,
            };
        }

        private AmlObject? Index(AmlFrame frame)
        {
            var source = Operand(frame);
            if (source == null || !TryIntegerOperand(frame, out var index))
                return null;
            var length = source switch
            {
                AmlPackage package => package.Elements.Length,
                AmlBuffer buffer => buffer.Data.Length,
                AmlString text => text.Data.Length,
                _ => -1,
            };
            if (length < 0)
                return Fail(AmlError.OperandType);
            if (index >= (ulong)length)
                return Fail(source is AmlPackage ? AmlError.PackageLimit : source is AmlBuffer ? AmlError.BufferLimit : AmlError.StringLimit);
            return Deliver(frame, new AmlIndexReference(source, (int)index));
        }

        private AmlObject? SizeOf(AmlFrame frame)
        {
            var name = SuperName(frame);
            if (name == null)
                return null;
            switch (Base(name))
            {
                case AmlInteger:
                    return new AmlInteger((ulong)Width);
                case AmlString text:
                    return new AmlInteger((ulong)text.Data.Length);
                case AmlBuffer buffer:
                    return new AmlInteger((ulong)buffer.Data.Length);
                case AmlPackage package:
                    return new AmlInteger((ulong)package.Elements.Length);
                case null:
                    return Fail(AmlError.Uninitialized);
                default:
                    return Fail(AmlError.OperandType);
            }
        }

        private AmlObject? ObjectType(AmlFrame frame)
        {
            var isValue = frame.Position < frame.End && frame.Code[frame.Position] == AmlOp.DerefOf;
            var name = SuperName(frame);
            if (name == null)
                return null;
            var found = Base(name);
            // DerefOf reads a field.
            if (isValue && found is AmlField field)
                found = Unread(field);
            var type = found is AmlIndexReference ? AmlType.BufferField : found?.Type ?? AmlType.Uninitialized;
            // \_SB and its like are scopes; the specification has no number for one.
            return new AmlInteger((ulong)(type == AmlType.Scope ? AmlType.Uninitialized : type));
        }

        // What reading a field gives, with zeros for the contents.
        private AmlObject Unread(AmlField field) =>
            field.IsAlwaysBuffer || field.Bits > (uint)(Width * BitsPerByte)
                ? new AmlBuffer(new byte[(field.Bits + BitsPerByte - 1) / BitsPerByte])
                : AmlInteger.Zero;

        // The result goes to the target that follows, if any, and is the term's value. The operators that convert give a name the
        // result's type; for the others it keeps its own.
        private AmlObject? Deliver(AmlFrame frame, AmlObject result, bool convert = true) =>
            TryTarget(frame, out var target) && Store(result, target, convert) ? result : null;

        private static byte[] Joined(byte[] first, byte[] second)
        {
            var data = new byte[first.Length + second.Length];
            Array.Copy(first, 0, data, 0, first.Length);
            Array.Copy(second, 0, data, first.Length, second.Length);
            return data;
        }

        private static byte[] Part(byte[] data, int start, int count)
        {
            var part = new byte[count];
            Array.Copy(data, start, part, 0, count);
            return part;
        }
    }
}
