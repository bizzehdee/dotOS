#nullable enable
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>
    /// One evaluation (#62): a method called from outside, or a table's own code, with every method it calls. It walks the
    /// bytecode directly. A step that fails records why in <see cref="Error"/> and gives null (or false), and every caller
    /// passes that on, so nothing here throws on bad bytecode. The parts: the term walk and control flow here; operators,
    /// names, stores, fields, synchronisation and tables in the files beside it.
    /// </summary>
    internal sealed partial class AmlEvaluation
    {
        // How many loop turns pass between two looks at the clock.
        private const int TurnsPerLook = 64;

        private readonly AmlInterpreter _interpreter;
        private readonly IAmlHost _host;
        private readonly AmlNamespace _names;
        private readonly ulong _deadline;
        private readonly List<AmlMutex> _held = new List<AmlMutex>();
        private int _syncLevel;
        private int _calls;
        private int _nesting;

        // Loops of the method that runs now, for Break and Continue.
        private int _loops;

        public AmlEvaluation(AmlInterpreter interpreter, IAmlHost host)
        {
            _interpreter = interpreter;
            _host = host;
            _names = interpreter.Names;
            _deadline = host.Nanoseconds + AmlLimits.EvaluationNanoseconds;
        }

        public AmlError Error { get; private set; }

        /// <summary>Where the error was: the scope and the offset in its table.</summary>
        public string Where { get; private set; } = string.Empty;

        private int Width => _interpreter.IntegerBytes;

        /// <summary>Runs a table's own code under <paramref name="scope"/>. A term that fails is reported and skipped where its end is known.</summary>
        public bool RunTable(AmlTable table, AmlNode scope)
        {
            var frame = new AmlFrame(table.Data, AmlTables.HeaderBytes, table.Data.Length, scope, null, table);
            return RunBlock(frame, table.Data.Length, scope);
        }

        /// <summary>Calls <paramref name="method"/>, whose node is <paramref name="node"/>; <see cref="AmlNothing"/> when it returns nothing.</summary>
        public AmlObject? Call(AmlNode node, AmlMethod method, AmlObject[] arguments)
        {
            if (method.Native != null)
                return method.Native(arguments) ?? Fail(AmlError.OperandType);
            if (_calls == AmlLimits.CallDepth)
                return Fail(AmlError.CallDepth);
            if (IsLate())
                return null;
            var serialized = method.IsSerialized;
            if (serialized && !Take(method.Mutex, Forever, out _, method.IgnoresLevel))
                return null;
            _calls++;
            var loops = _loops;
            _loops = 0;
            var frame = new AmlFrame(method.Code, method.Start, method.End, node, method, null);
            for (var i = 0; i < arguments.Length; i++)
                frame.Arguments[i].Value = arguments[i];
            var ran = RunBlock(frame, method.End, node);
            if (frame.Created != null)
            {
                foreach (var made in frame.Created)
                    made.Remove();
            }

            _calls--;
            _loops = loops;
            // Even after a failure: another evaluation may need the method.
            if (serialized)
            {
                Drop(method.Mutex);
                // Also when the method leaves a mutex taken, as ACPICA: firmware takes mutexes in a method made for that, and
                // the serialized methods it calls before the release have to be allowed.
                if (method.Mutex.Depth == 0)
                    _syncLevel = method.Mutex.PreviousLevel;
            }

            return !ran ? null : frame.Result ?? AmlNothing.Instance;
        }

        /// <summary>Lets go of every mutex the evaluation still holds, at its end.</summary>
        public void ReleaseAll()
        {
            for (var i = _held.Count - 1; i >= 0; i--)
            {
                _held[i].Owner = null;
                _held[i].Depth = 0;
            }

            _held.Clear();
            _syncLevel = 0;
        }

        /// <summary>Records the first failure; always null, so a caller can return it.</summary>
        private AmlObject? Fail(AmlError error)
        {
            if (Error == AmlError.None)
                Error = error;
            return null;
        }

        private bool IsLate()
        {
            if (_host.Nanoseconds < _deadline)
                return false;
            Fail(AmlError.Deadline);
            return true;
        }

        // Runs terms up to `end`, with names made in `scope`.
        private bool RunBlock(AmlFrame frame, int end, AmlNode scope)
        {
            var outerEnd = frame.End;
            var outerScope = frame.Scope;
            frame.End = end;
            frame.Scope = scope;
            var ok = true;
            for (var terms = 1; ok && frame.Position < end && frame.Flow == AmlFlow.Next; terms++)
            {
                if (terms % TurnsPerLook == 0 && IsLate())
                    return false;
                var start = frame.Position;
                if (Term(frame) != null)
                    continue;
                if (Where.Length == 0)
                    Where = scope + " at offset " + start.ToString();
                ok = (frame.Method == null || _interpreter.GoesOnAfter != null) && TrySkip(frame, start, end);
            }

            if (ok)
                frame.Position = end;
            frame.End = outerEnd;
            frame.Scope = outerScope;
            return ok;
        }

        // A table's own code (#62): one bad device must not cost the machine the rest of the table.
        private bool TrySkip(AmlFrame frame, int start, int end)
        {
            if (Error == AmlError.Deadline || Error == AmlError.Nesting)
                return false;
            frame.Position = start;
            frame.End = end;
            if (!TrySkipTerm(frame))
                return false;
            var error = Error;
            var where = Where;
            Error = AmlError.None;
            Where = string.Empty;
            var goesOn = _interpreter.GoesOnAfter?.Invoke(error, where) ?? false;
            if (frame.Method != null)
                return goesOn || Fail(error) != null;
            _host.LoadProblem(error, where);
            return true;
        }

        private bool TryOpcode(AmlFrame frame, out int opcode, bool keepError = false)
        {
            opcode = 0;
            if (frame.Position >= frame.End)
                return keepError ? false : Fail(AmlError.Truncated) != null;
            opcode = frame.Code[frame.Position++];
            if (opcode != AmlOp.Extended)
                return true;
            if (frame.Position >= frame.End)
                return keepError ? false : Fail(AmlError.Truncated) != null;
            opcode = 0x100 + frame.Code[frame.Position++];
            return true;
        }

        // A PkgLength: `end` is where what it covers ends, inside the enclosing block.
        private bool TryLength(AmlFrame frame, out int end, bool keepError = false)
        {
            var start = frame.Position;
            end = 0;
            if (!TryNumber(frame, out var length) || length > (uint)(frame.End - start) || start + (int)length < frame.Position)
                return keepError ? false : Fail(AmlError.Truncated) != null;
            end = start + (int)length;
            return true;
        }

        // The number in a PkgLength's encoding, which field lists use for bits.
        private static bool TryNumber(AmlFrame frame, out uint number)
        {
            number = 0;
            if (frame.Position >= frame.End)
                return false;
            var lead = frame.Code[frame.Position++];
            var more = lead >> 6;
            if (more > frame.End - frame.Position)
                return false;
            number = (uint)(more == 0 ? lead & 0x3F : lead & 0x0F);
            for (var i = 0; i < more; i++)
                number |= (uint)frame.Code[frame.Position++] << (4 + 8 * i);
            return true;
        }

        private bool TryBytes(AmlFrame frame, int count, out ulong value)
        {
            value = 0;
            if (count > frame.End - frame.Position)
                return Fail(AmlError.Truncated) != null;
            for (var i = 0; i < count; i++)
                value |= (ulong)frame.Code[frame.Position++] << (8 * i);
            return true;
        }

        private AmlPath? Path(AmlFrame frame)
        {
            var at = frame.Position;
            var path = AmlPath.Read(frame.Code, ref at, frame.End);
            if (path == null)
            {
                Fail(AmlError.BadName);
                return null;
            }

            frame.Position = at;
            return path;
        }

        // One term. Its value; AmlNothing for one without; null when it failed.
        private AmlObject? Term(AmlFrame frame)
        {
            if (_nesting == AmlLimits.Nesting)
                return Fail(AmlError.Nesting);
            _nesting++;
            var value = frame.Position < frame.End && AmlPath.IsStart(frame.Code[frame.Position])
                ? NameTerm(frame)
                : TryOpcode(frame, out var opcode) ? Operation(frame, opcode) : null;
            _nesting--;
            return value;
        }

        // A name where a value goes: a method is called, anything else is read.
        private AmlObject? NameTerm(AmlFrame frame)
        {
            var path = Path(frame);
            if (path == null)
                return null;
            var node = _names.Find(path, frame.Scope);
            if (node == null)
                return Fail(AmlError.NotFound);
            if (!(node.Object is AmlMethod method))
                return Read(node);
            var arguments = new AmlObject[method.Arguments];
            for (var i = 0; i < arguments.Length; i++)
            {
                var argument = Operand(frame);
                if (argument == null)
                    return null;
                arguments[i] = argument;
            }

            return Call(node, method, arguments);
        }

        // A term that must have a value.
        private AmlObject? Operand(AmlFrame frame)
        {
            var value = Term(frame);
            return value is AmlNothing ? Fail(AmlError.OperandType) : value;
        }

        private bool TryIntegerOperand(AmlFrame frame, out ulong value)
        {
            value = 0;
            var operand = Operand(frame);
            if (operand == null)
                return false;
            return AmlConvert.TryInteger(operand, Width, isExplicit: false, out value) || Fail(AmlError.OperandType) != null;
        }

        private AmlObject? Operation(AmlFrame frame, int opcode)
        {
            switch (opcode)
            {
                case AmlOp.Zero:
                    return AmlInteger.Zero;
                case AmlOp.One:
                    return new AmlInteger(1);
                case AmlOp.Ones:
                    return Integer(ulong.MaxValue);
                case AmlOp.Byte:
                    return TryBytes(frame, 1, out var b) ? new AmlInteger(b) : null;
                case AmlOp.Word:
                    return TryBytes(frame, 2, out var w) ? new AmlInteger(w) : null;
                case AmlOp.DWord:
                    return TryBytes(frame, 4, out var d) ? new AmlInteger(d) : null;
                case AmlOp.QWord:
                    return TryBytes(frame, 8, out var q) ? Integer(q) : null;
                case AmlOp.String:
                    return Text(frame);
                case AmlOp.Buffer:
                    return Buffer(frame);
                case AmlOp.Package:
                case AmlOp.VariablePackage:
                    return Package(frame, opcode == AmlOp.VariablePackage);
                case AmlOp.Revision:
                    return new AmlInteger(AmlInterpreter.Revision);
                case AmlOp.Timer:
                    return Integer(_host.Nanoseconds / 100);
                case AmlOp.Debug:
                    return AmlDebug.Instance;
                case AmlOp.NoOperation:
                case AmlOp.BreakPoint:
                    return AmlNothing.Instance;
                case AmlOp.If:
                    return If(frame);
                case AmlOp.Else:
                    // One whose If ran is skipped there; one without an If never runs.
                    return SkipBlock(frame);
                case AmlOp.While:
                    return While(frame);
                case AmlOp.Break:
                case AmlOp.Continue:
                    if (_loops == 0)
                        return Fail(AmlError.BadOpcode);
                    frame.Flow = opcode == AmlOp.Break ? AmlFlow.Break : AmlFlow.Continue;
                    return AmlNothing.Instance;
                case AmlOp.Return:
                    return Return(frame);
                case AmlOp.Fatal:
                    return TryBytes(frame, 1, out var type) && TryBytes(frame, 4, out var code) && TryIntegerOperand(frame, out var argument)
                        ? Fatal((byte)type, (uint)code, argument) : null;
            }

            if (opcode >= AmlOp.Local0 && opcode <= AmlOp.Arg6)
                return Slot(frame, opcode)?.Value ?? Fail(AmlError.Uninitialized);
            return Declaration(frame, opcode, out var declared) ? declared
                : Synchronisation(frame, opcode, out var synchronised) ? synchronised
                : Operator(frame, opcode);
        }

        private AmlObject? If(AmlFrame frame)
        {
            if (!TryLength(frame, out var end))
                return null;
            var outerEnd = frame.End;
            frame.End = end;
            var tested = TryIntegerOperand(frame, out var condition);
            frame.End = outerEnd;
            if (!tested || (condition != 0 && !RunBlock(frame, end, frame.Scope)))
                return null;
            // A flow change leaves the block early, and nothing after it runs; the position still has to be right for a loop.
            frame.Position = end;
            if (frame.Position >= frame.End || frame.Code[frame.Position] != AmlOp.Else)
                return AmlNothing.Instance;
            frame.Position++;
            if (!TryLength(frame, out var otherwise))
                return null;
            if (condition == 0 && !RunBlock(frame, otherwise, frame.Scope))
                return null;
            frame.Position = otherwise;
            return AmlNothing.Instance;
        }

        private AmlObject? SkipBlock(AmlFrame frame)
        {
            if (!TryLength(frame, out var end))
                return null;
            frame.Position = end;
            return AmlNothing.Instance;
        }

        private AmlObject? While(AmlFrame frame)
        {
            if (!TryLength(frame, out var end))
                return null;
            var start = frame.Position;
            var outerEnd = frame.End;
            var limit = _host.Nanoseconds + AmlLimits.LoopNanoseconds;
            _loops++;
            AmlObject? result = AmlNothing.Instance;
            for (var turn = 1; ; turn++)
            {
                frame.Position = start;
                frame.End = end;
                var tested = TryIntegerOperand(frame, out var condition);
                frame.End = outerEnd;
                if (!tested)
                    result = null;
                if (!tested || condition == 0)
                    break;
                if (!RunBlock(frame, end, frame.Scope))
                {
                    result = null;
                    break;
                }

                if (frame.Flow == AmlFlow.Break || frame.Flow == AmlFlow.Return)
                    break;
                frame.Flow = AmlFlow.Next;
                if (turn % TurnsPerLook == 0 && (IsLate() || _host.Nanoseconds >= limit))
                {
                    result = Fail(AmlError.LoopTimeout);
                    break;
                }
            }

            _loops--;
            if (frame.Flow == AmlFlow.Break)
                frame.Flow = AmlFlow.Next;
            frame.Position = end;
            return result;
        }

        private AmlObject? Return(AmlFrame frame)
        {
            var value = Operand(frame);
            if (value == null)
                return null;
            frame.Result = value;
            frame.Flow = AmlFlow.Return;
            return AmlNothing.Instance;
        }

        private AmlObject Fatal(byte type, uint code, ulong argument)
        {
            _host.Fatal(type, code, argument);
            return AmlNothing.Instance;
        }

        private static AmlSlot Slot(AmlFrame frame, int opcode) =>
            opcode <= AmlOp.Local7 ? frame.Locals[opcode - AmlOp.Local0] : frame.Arguments[opcode - AmlOp.Arg0];

        private AmlInteger Integer(ulong value) => new AmlInteger(Width == 8 ? value : (uint)value);

        private AmlInteger Truth(bool value) => value ? Integer(ulong.MaxValue) : AmlInteger.Zero;

        private AmlObject? Text(AmlFrame frame)
        {
            var end = frame.Position;
            while (end < frame.End && frame.Code[end] != 0)
                end++;
            if (end == frame.End)
                return Fail(AmlError.Truncated);
            var data = new byte[end - frame.Position];
            System.Array.Copy(frame.Code, frame.Position, data, 0, data.Length);
            frame.Position = end + 1;
            return new AmlString(data);
        }

        private AmlObject? Buffer(AmlFrame frame)
        {
            if (!TryLength(frame, out var end))
                return null;
            var outerEnd = frame.End;
            frame.End = end;
            var sized = TryIntegerOperand(frame, out var size);
            frame.End = outerEnd;
            if (!sized)
                return null;
            var given = end - frame.Position;
            if (size > AmlLimits.BufferBytes)
                return Fail(AmlError.TooLarge);
            var data = new byte[(int)size > given ? (int)size : given];
            System.Array.Copy(frame.Code, frame.Position, data, 0, given);
            frame.Position = end;
            return new AmlBuffer(data);
        }

        private AmlObject? Package(AmlFrame frame, bool isVariable)
        {
            if (!TryLength(frame, out var end))
                return null;
            var outerEnd = frame.End;
            frame.End = end;
            var package = Elements(frame, isVariable);
            frame.End = outerEnd;
            frame.Position = end;
            return package;
        }

        private AmlObject? Elements(AmlFrame frame, bool isVariable)
        {
            if (!(isVariable ? TryIntegerOperand(frame, out var count) : TryBytes(frame, 1, out count)))
                return null;
            if (count > AmlLimits.PackageElements)
                return Fail(AmlError.TooLarge);
            var elements = new AmlObject?[(int)count];
            // Elements past the count are left out, as ACPICA does.
            for (var i = 0; i < elements.Length && frame.Position < frame.End; i++)
            {
                if (!AmlPath.IsStart(frame.Code[frame.Position]))
                {
                    elements[i] = Operand(frame);
                    if (elements[i] == null)
                        return null;
                    continue;
                }

                var path = Path(frame);
                if (path == null)
                    return null;
                var named = new AmlNamedElement(path, frame.Scope);
                var node = _names.Find(path, frame.Scope);
                // A value is taken as it is now; a field, or a name that comes later, when the element is used.
                elements[i] = node?.Object is AmlInteger or AmlString or AmlBuffer or AmlPackage ? node.Object : named;
            }

            return new AmlPackage(elements);
        }
    }
}
