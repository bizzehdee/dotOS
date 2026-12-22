#nullable enable
using System;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>Fields: making them from their lists, and reading and writing them in units of their access size.</summary>
    internal sealed partial class AmlEvaluation
    {
        private const byte FieldReserved = 0x00;
        private const byte FieldAccess = 0x01;
        private const byte FieldConnection = 0x02;
        private const byte FieldExtendedAccess = 0x03;

        // Field, BankField and IndexField: what they are in, the flags, then the list.
        private AmlObject? Fields(AmlFrame frame, int opcode)
        {
            if (!TryLength(frame, out var end))
                return null;
            var outerEnd = frame.End;
            frame.End = end;
            var made = TryFields(frame, opcode);
            frame.End = outerEnd;
            frame.Position = end;
            return made ? AmlNothing.Instance : null;
        }

        private bool TryFields(AmlFrame frame, int opcode)
        {
            AmlRegion? region = null;
            AmlField? selector = null, data = null;
            ulong bank = 0;
            var kind = opcode == AmlOp.Field ? AmlFieldKind.Region : opcode == AmlOp.BankField ? AmlFieldKind.Bank : AmlFieldKind.Index;
            if (kind != AmlFieldKind.Index && !TryNamed(frame, out region))
                return false;
            if (kind != AmlFieldKind.Region && !TryNamed(frame, out selector))
                return false;
            if (kind == AmlFieldKind.Index && !TryNamed(frame, out data))
                return false;
            if (kind == AmlFieldKind.Bank && !TryIntegerOperand(frame, out bank))
                return false;
            if (!TryBytes(frame, 1, out var given))
                return false;
            var flags = (byte)given;
            ulong bit = 0;
            while (frame.Position < frame.End)
            {
                switch (frame.Code[frame.Position])
                {
                    case FieldReserved:
                        frame.Position++;
                        if (!TryNumber(frame, out var skipped))
                            return Fail(AmlError.Truncated) != null;
                        bit += skipped;
                        break;
                    case FieldAccess:
                    case FieldExtendedAccess:
                        // The type, its attributes, and for the extended kind a length: the last two are for serial buses.
                        var more = frame.Code[frame.Position++] == FieldAccess ? 1 : 2;
                        if (!TryBytes(frame, 1, out var access) || !TryBytes(frame, more, out _))
                            return false;
                        flags = (byte)((flags & ~AmlField.AccessMask) | ((byte)access & AmlField.AccessMask));
                        break;
                    case FieldConnection:
                        // The serial or GPIO connection of what follows: those regions have no handler yet.
                        frame.Position++;
                        if (frame.Position < frame.End && AmlPath.IsStart(frame.Code[frame.Position]) ? Path(frame) == null : Operand(frame) == null)
                            return false;
                        break;
                    default:
                        var path = AmlPath.ReadSegment(frame.Code, frame.Position, frame.End);
                        if (path == null)
                            return Fail(AmlError.BadName) != null;
                        frame.Position += AmlPath.SegmentBytes;
                        if (!TryNumber(frame, out var bits))
                            return Fail(AmlError.Truncated) != null;
                        if (!AmlField.IsAccess(flags))
                            return Fail(AmlError.OperandValue) != null;
                        var field = new AmlField(kind, flags, bit, bits)
                        {
                            Region = region,
                            Selector = selector,
                            Data = data,
                            Bank = bank,
                        };
                        if (MakeNode(frame, path, field) == null)
                            return false;
                        bit += bits;
                        break;
                }
            }

            return true;
        }

        // A name that must be a `T` already.
        private bool TryNamed<T>(AmlFrame frame, out T? found)
            where T : AmlObject
        {
            found = null;
            var path = Path(frame);
            if (path == null)
                return false;
            var node = _names.Find(path, frame.Scope);
            if (node == null)
                return Fail(AmlError.NotFound) != null;
            found = node.Object as T;
            return found != null || Fail(AmlError.OperandType) != null;
        }

        private AmlObject? BufferField(AmlFrame frame, int opcode)
        {
            var source = Operand(frame);
            if (source == null || !TryIntegerOperand(frame, out var index))
                return null;
            ulong bits;
            if (opcode == AmlOp.CreateField)
            {
                if (!TryIntegerOperand(frame, out bits))
                    return null;
            }
            else
            {
                bits = opcode switch
                {
                    AmlOp.CreateBitField => 1,
                    AmlOp.CreateByteField => 8,
                    AmlOp.CreateWordField => 16,
                    AmlOp.CreateDWordField => 32,
                    _ => 64,
                };
            }

            var path = Path(frame);
            if (path == null)
                return null;
            if (!(source is AmlBuffer buffer))
                return Fail(AmlError.OperandType);
            if (bits == 0)
                return Fail(AmlError.OperandValue);
            var available = (ulong)buffer.Data.Length * BitsPerByte;
            var inBits = opcode == AmlOp.CreateField || opcode == AmlOp.CreateBitField;
            if (index >= available || bits > available || (inBits ? index : index * BitsPerByte) > available - bits)
                return Fail(AmlError.BufferLimit);
            return Make(frame, path, new AmlField(AmlFieldKind.Buffer, 0, inBits ? index : index * BitsPerByte, (uint)bits)
            {
                Buffer = buffer,
                IsAlwaysBuffer = opcode == AmlOp.CreateField,
            });
        }

        /// <summary>A field's value: an integer, or a buffer when it does not fit one.</summary>
        private AmlObject? ReadField(AmlField field)
        {
            if (!TryBeginField(field, out var locked))
                return null;
            var data = new byte[(field.Bits + BitsPerByte - 1) / BitsPerByte];
            var unitBits = field.AccessBytes * BitsPerByte;
            var ok = true;
            for (long at = -field.StartBit, unit = 0; ok && at < field.Bits; at += unitBits, unit++)
            {
                ok = TryUnit(field, (ulong)unit, write: false, out var value, 0);
                for (var bit = 0; ok && bit < unitBits; bit += BitsPerByte)
                    Put(data, field.Bits, at + bit, (byte)(value >> bit));
            }

            EndField(locked);
            if (!ok)
                return null;
            if (field.IsAlwaysBuffer || field.Bits > (uint)(Width * BitsPerByte))
                return new AmlBuffer(data);
            ulong result = 0;
            for (var i = 0; i < data.Length; i++)
                result |= (ulong)data[i] << (BitsPerByte * i);
            return new AmlInteger(result);
        }

        // Stores to a field: what is longer is cut, what is shorter is followed by zeros.
        private bool WriteField(AmlField field, AmlObject value)
        {
            var data = value switch
            {
                AmlInteger integer => AmlConvert.Bytes(integer.Value, sizeof(ulong)),
                AmlString text => text.Data,
                AmlBuffer buffer => buffer.Data,
                _ => null,
            };
            if (data == null)
                return Fail(AmlError.OperandType) != null;
            if (!TryBeginField(field, out var locked))
                return false;
            var unitBits = field.AccessBytes * BitsPerByte;
            var ok = true;
            for (long at = -field.StartBit, unit = 0; ok && at < field.Bits; at += unitBits, unit++)
            {
                ulong datum = 0, mask = 0;
                for (var bit = 0; bit < unitBits; bit += BitsPerByte)
                {
                    datum |= (ulong)Take(data, field.Bits, at + bit) << bit;
                    mask |= (ulong)Covered(field.Bits, at + bit) << bit;
                }

                var all = unitBits == 64 ? ulong.MaxValue : (1UL << unitBits) - 1;
                if (mask != all)
                {
                    // Some of the unit belongs to other fields.
                    ulong others = 0;
                    var rule = field.Flags & AmlField.UpdateMask;
                    if (field.Kind == AmlFieldKind.Buffer || rule == AmlField.UpdatePreserve)
                        ok = TryUnit(field, (ulong)unit, write: false, out others, 0);
                    else if (rule == AmlField.UpdateOnes)
                        others = all;
                    datum |= others & all & ~mask;
                }

                ok = ok && TryUnit(field, (ulong)unit, write: true, out _, datum);
            }

            EndField(locked);
            return ok;
        }

        private bool TryBeginField(AmlField field, out bool locked)
        {
            const byte lockRule = 0x10;
            locked = false;
            if (field.Bits / BitsPerByte > AmlLimits.BufferBytes)
                return Fail(AmlError.TooLarge) != null;
            // Fields behind registers that are such fields themselves go deep.
            if (_nesting == AmlLimits.Nesting)
                return Fail(AmlError.Nesting) != null;
            if (field.Kind != AmlFieldKind.Buffer && (field.Flags & lockRule) != 0)
            {
                if (!Take(_interpreter.GlobalLock, Forever, out _, ignoreLevel: true))
                    return false;
                locked = true;
            }

            _nesting++;
            return true;
        }

        private void EndField(bool locked)
        {
            _nesting--;
            if (locked)
                Drop(_interpreter.GlobalLock);
        }

        // Reads or writes one access unit of a field.
        private bool TryUnit(AmlField field, ulong unit, bool write, out ulong value, ulong datum)
        {
            value = datum;
            var offset = field.BaseByte + unit * (uint)field.AccessBytes;
            switch (field.Kind)
            {
                case AmlFieldKind.Buffer:
                    var data = field.Buffer!.Data;
                    if (offset >= (ulong)data.Length)
                        return Fail(AmlError.BufferLimit) != null;
                    if (write)
                        data[(int)offset] = (byte)datum;
                    else
                        value = data[(int)offset];
                    return true;
                case AmlFieldKind.Index:
                    if (IsLate() || !TrySelect(field.Selector!, offset))
                        return false;
                    if (write)
                        return WriteField(field.Data!, new AmlInteger(datum));
                    var read = ReadField(field.Data!);
                    return read != null && AmlConvert.TryInteger(read, sizeof(ulong), isExplicit: false, out value);
                case AmlFieldKind.Bank:
                    if (IsLate() || !TrySelect(field.Selector!, field.Bank))
                        return false;
                    return TryRegion(field.Region!, offset, field.AccessBytes, write, ref value);
                default:
                    return TryRegion(field.Region!, offset, field.AccessBytes, write, ref value);
            }
        }

        // Cut to fit, the number would select another register than the one meant.
        private bool TrySelect(AmlField selector, ulong number) =>
            selector.Bits < sizeof(ulong) * BitsPerByte && number >> (int)selector.Bits != 0
                ? Fail(AmlError.RegisterLimit) != null
                : WriteField(selector, new AmlInteger(number));

        private bool TryRegion(AmlRegion region, ulong offset, int bytes, bool write, ref ulong value)
        {
            if (!TryPlace(region))
                return false;
            // The region itself may reach past the last address.
            if ((ulong)bytes > region.Length || offset > region.Length - (ulong)bytes || region.Start > ulong.MaxValue - offset - (ulong)(bytes - 1))
                return Fail(AmlError.RegionLimit) != null;
            if (region.Table != null)
            {
                if (write)
                    return Fail(AmlError.Refused) != null;
                value = 0;
                for (var i = 0; i < bytes; i++)
                    value |= (ulong)region.Table[(int)offset + i] << (BitsPerByte * i);
                return true;
            }

            var address = region.Start + offset;
            if (region.Space == AmlSpace.PciConfig && !TryPciAddress(region, address, bytes, out address))
                return false;
            var error = _host.AccessRegion(region, address, bytes, write, ref value);
            return error == AmlError.None || Fail(error) != null;
        }

        // The eight bits of a field of `bits` bits that start at `at`, which may lie partly or wholly outside it.
        private static byte Take(byte[] data, uint bits, long at)
        {
            var result = 0;
            for (var i = 0; i < BitsPerByte; i++)
            {
                var bit = at + i;
                if (bit >= 0 && bit < bits && bit / BitsPerByte < data.Length && (data[bit / BitsPerByte] >> (int)(bit % BitsPerByte) & 1) != 0)
                    result |= 1 << i;
            }

            return (byte)result;
        }

        private static byte Covered(uint bits, long at)
        {
            var result = 0;
            for (var i = 0; i < BitsPerByte; i++)
            {
                if (at + i >= 0 && at + i < bits)
                    result |= 1 << i;
            }

            return (byte)result;
        }

        private static void Put(byte[] data, uint bits, long at, byte value)
        {
            for (var i = 0; i < BitsPerByte; i++)
            {
                var bit = at + i;
                if (bit >= 0 && bit < bits && (value >> i & 1) != 0)
                    data[bit / BitsPerByte] |= (byte)(1 << (int)(bit % BitsPerByte));
            }
        }
    }
}
