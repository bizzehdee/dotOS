#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>The terms that make names, and the walk over a term that does not run it.</summary>
    internal sealed partial class AmlEvaluation
    {
        private const int MethodArgumentMask = 0x07;
        private const int MethodSerialized = 0x08;
        private const int SyncLevelMask = 0x0F;

        // Whether `opcode` is one of these; `result` is then the term's.
        private bool Declaration(AmlFrame frame, int opcode, out AmlObject? result)
        {
            switch (opcode)
            {
                case AmlOp.Name:
                    result = Name(frame);
                    return true;
                case AmlOp.Alias:
                    result = Alias(frame);
                    return true;
                case AmlOp.External:
                    // For compilers and disassemblers only.
                    result = Path(frame) != null && TryBytes(frame, 2, out _) ? AmlNothing.Instance : null;
                    return true;
                case AmlOp.Scope:
                    result = Scope(frame);
                    return true;
                case AmlOp.Method:
                    result = Method(frame);
                    return true;
                case AmlOp.Device:
                case AmlOp.ThermalZone:
                case AmlOp.Processor:
                case AmlOp.PowerResource:
                    result = Container(frame, opcode);
                    return true;
                case AmlOp.Mutex:
                    var mutex = Path(frame);
                    result = mutex != null && TryBytes(frame, 1, out var level)
                        ? Make(frame, mutex, new AmlMutex((int)level & SyncLevelMask)) : null;
                    return true;
                case AmlOp.Event:
                    var signalled = Path(frame);
                    result = signalled == null ? null : Make(frame, signalled, new AmlEvent());
                    return true;
                case AmlOp.OperationRegion:
                    result = Region(frame);
                    return true;
                case AmlOp.DataTableRegion:
                    result = TableRegion(frame);
                    return true;
                case AmlOp.Field:
                case AmlOp.BankField:
                case AmlOp.IndexField:
                    result = Fields(frame, opcode);
                    return true;
                case AmlOp.CreateField:
                case AmlOp.CreateBitField:
                case AmlOp.CreateByteField:
                case AmlOp.CreateWordField:
                case AmlOp.CreateDWordField:
                case AmlOp.CreateQWordField:
                    result = BufferField(frame, opcode);
                    return true;
                default:
                    result = null;
                    return false;
            }
        }

        // Makes a name. The one who made it owns it: a method until it ends, a table until it is unloaded.
        private AmlObject? Make(AmlFrame frame, AmlPath path, AmlObject? value, AmlNode? aliasOf = null) =>
            MakeNode(frame, path, value, aliasOf) == null ? null : AmlNothing.Instance;

        private AmlNode? MakeNode(AmlFrame frame, AmlPath path, AmlObject? value, AmlNode? aliasOf = null)
        {
            var parent = path.Segments.Length == 0 ? null : _names.FindParent(path, frame.Scope);
            if (parent == null)
            {
                Fail(path.Segments.Length == 0 ? AmlError.BadName : AmlError.NotFound);
                return null;
            }

            var name = path.Segments[path.Segments.Length - 1];
            if (parent.Find(name) != null)
            {
                // Two evaluations in one method at once, perhaps: from now on they take turns.
                if (frame.Method != null)
                    frame.Method.MakeTurns();
                Fail(AmlError.AlreadyExists);
                return null;
            }

            var node = parent.Add(name, value);
            node.AliasOf = aliasOf;
            if (frame.Table != null)
                frame.Table.Nodes.Add(node);
            else
                (frame.Created ??= new System.Collections.Generic.List<AmlNode>()).Add(node);
            return node;
        }

        private AmlObject? Name(AmlFrame frame)
        {
            var path = Path(frame);
            var value = path == null ? null : Operand(frame);
            var copy = value == null ? null : Copy(value);
            return copy == null ? null : Make(frame, path!, copy);
        }

        private AmlObject? Alias(AmlFrame frame)
        {
            var source = Path(frame);
            var alias = source == null ? null : Path(frame);
            if (alias == null)
                return null;
            var node = _names.Find(source!, frame.Scope);
            return node == null ? Fail(AmlError.NotFound) : Make(frame, alias, node.Object, node);
        }

        private AmlObject? Scope(AmlFrame frame)
        {
            if (!TryLength(frame, out var end))
                return null;
            var path = Path(frame);
            if (path == null)
                return null;
            var node = _names.Find(path, frame.Scope);
            if (node == null)
                return Fail(AmlError.NotFound);
            if (!(node.Object is AmlScopeObject))
                return Fail(AmlError.OperandType);
            return RunBlock(frame, end, node) ? AmlNothing.Instance : null;
        }

        private AmlObject? Method(AmlFrame frame)
        {
            if (!TryLength(frame, out var end))
                return null;
            var path = Path(frame);
            if (path == null || !TryBytes(frame, 1, out var flags))
                return null;
            if (frame.Position > end)
                return Fail(AmlError.Truncated);
            var method = new AmlMethod(
                frame.Code, frame.Position, end, (int)flags & MethodArgumentMask, (flags & MethodSerialized) != 0, (int)(flags >> 4));
            frame.Position = end;
            return Make(frame, path, method);
        }

        private AmlObject? Container(AmlFrame frame, int opcode)
        {
            if (!TryLength(frame, out var end))
                return null;
            var path = Path(frame);
            if (path == null)
                return null;
            ulong first = 0, second = 0, third = 0;
            var type = AmlType.Device;
            if (opcode == AmlOp.ThermalZone)
            {
                type = AmlType.ThermalZone;
            }
            else if (opcode == AmlOp.Processor)
            {
                type = AmlType.Processor;
                if (!TryBytes(frame, 1, out first) || !TryBytes(frame, 4, out second) || !TryBytes(frame, 1, out third))
                    return null;
            }
            else if (opcode == AmlOp.PowerResource)
            {
                type = AmlType.PowerResource;
                if (!TryBytes(frame, 1, out first) || !TryBytes(frame, 2, out second))
                    return null;
            }

            if (frame.Position > end)
                return Fail(AmlError.Truncated);
            var node = MakeNode(frame, path, new AmlScopeObject(type, (uint)first, (uint)second, (uint)third));
            return node != null && RunBlock(frame, end, node) ? AmlNothing.Instance : null;
        }

        // A table's own regions are placed when they are first used, or once every table is loaded, since tables call what comes
        // later to place them.
        private AmlObject? Region(AmlFrame frame)
        {
            var path = Path(frame);
            if (path == null || !TryBytes(frame, 1, out var space))
                return null;
            var start = frame.Position;
            var region = new AmlRegion((AmlSpace)space);
            if (frame.Table != null && TrySkipTerm(frame) && TrySkipTerm(frame))
            {
                region.Pending = new AmlFrame(frame.Code, start, frame.Position, frame.Scope, null, frame.Table);
            }
            else
            {
                frame.Position = start;
                if (!TryPlace(frame, region))
                    return null;
            }

            var node = MakeNode(frame, path, region);
            if (node == null)
                return null;
            region.Node = node;
            return AmlNothing.Instance;
        }

        private bool TryPlace(AmlFrame frame, AmlRegion region)
        {
            if (!TryIntegerOperand(frame, out var start) || !TryIntegerOperand(frame, out var length))
                return false;
            region.Start = start;
            region.Length = length;
            return true;
        }

        /// <summary>Works out where a table's region is, if that has not been done.</summary>
        internal bool TryPlace(AmlRegion region)
        {
            var pending = region.Pending;
            if (pending == null)
                return true;
            // Taken away first: one that is placed by reading itself fails rather than going round.
            region.Pending = null;
            var start = pending.Position;
            if (TryPlace(pending, region))
                return true;
            pending.Position = start;
            region.Pending = pending;
            return false;
        }

        private AmlObject? TableRegion(AmlFrame frame)
        {
            var path = Path(frame);
            if (path == null)
                return null;
            var names = new string[3];
            for (var i = 0; i < names.Length; i++)
            {
                if (!TryText(frame, out names[i]))
                    return null;
            }

            var table = _host.FindTable(names[0], names[1], names[2]);
            if (table == null)
                return Fail(AmlError.NotFound);
            var region = new AmlRegion(AmlSpace.SystemMemory) { Length = (ulong)table.Length, Table = table };
            var node = MakeNode(frame, path, region);
            if (node == null)
                return null;
            region.Node = node;
            return AmlNothing.Instance;
        }

        private bool TryText(AmlFrame frame, out string text)
        {
            text = string.Empty;
            var value = Operand(frame);
            if (value == null)
                return false;
            var given = AmlConvert.ToText(value, Width);
            if (given == null)
                return Fail(AmlError.OperandType) != null;
            text = given.ToString();
            return true;
        }

        // Moves past one term without running it. False, with no error recorded, when its end cannot be known.
        private bool TrySkipTerm(AmlFrame frame)
        {
            if (_nesting == AmlLimits.Nesting)
                return false;
            _nesting++;
            var skipped = TrySkipAny(frame);
            _nesting--;
            return skipped;
        }

        private bool TrySkipAny(AmlFrame frame)
        {
            var terms = 0;
            if (frame.Position < frame.End && AmlPath.IsStart(frame.Code[frame.Position]))
            {
                // How many arguments an unknown name takes cannot be known. ACPICA, and so its test suite, takes it for none.
                if (!TrySkipName(frame, out var node) || (node == null && _interpreter.GoesOnAfter == null))
                    return false;
                terms = node?.Object is AmlMethod method ? method.Arguments : 0;
            }
            else
            {
                if (!TryOpcode(frame, out var opcode, keepError: true))
                    return false;
                if (AmlOp.HasLength(opcode))
                {
                    if (!TryLength(frame, out var end, keepError: true))
                        return false;
                    frame.Position = end;
                    return true;
                }

                if (opcode == AmlOp.String)
                {
                    while (frame.Position < frame.End && frame.Code[frame.Position] != 0)
                        frame.Position++;
                    return TrySkipBytes(frame, 1);
                }

                if (opcode == AmlOp.Match)
                {
                    return TrySkipTerm(frame) && TrySkipBytes(frame, 1) && TrySkipTerm(frame) && TrySkipBytes(frame, 1)
                        && TrySkipTerm(frame) && TrySkipTerm(frame);
                }

                for (var names = AmlOp.LeadingNames(opcode); names > 0; names--)
                {
                    if (!TrySkipName(frame, out _))
                        return false;
                }

                terms = AmlOp.Terms(opcode);
                if (terms < 0 || !TrySkipBytes(frame, AmlOp.LeadingBytes(opcode)))
                    return false;
                for (var i = 0; i < terms; i++)
                {
                    // Here a name is only named, never called, so it need not be known.
                    var isName = AmlOp.IsSuperName(opcode, i) && frame.Position < frame.End && AmlPath.IsStart(frame.Code[frame.Position]);
                    if (!(isName ? TrySkipName(frame, out _) : TrySkipTerm(frame)))
                        return false;
                }

                if (opcode == AmlOp.Acquire)
                    return TrySkipBytes(frame, 2);
                return !AmlOp.EndsWithName(opcode) || TrySkipName(frame, out _);
            }

            for (; terms > 0; terms--)
            {
                if (!TrySkipTerm(frame))
                    return false;
            }

            return true;
        }

        private bool TrySkipName(AmlFrame frame, out AmlNode? node)
        {
            node = null;
            var at = frame.Position;
            var path = AmlPath.Read(frame.Code, ref at, frame.End);
            if (path == null)
                return false;
            frame.Position = at;
            node = _names.Find(path, frame.Scope);
            return true;
        }

        private static bool TrySkipBytes(AmlFrame frame, int count)
        {
            if (count > frame.End - frame.Position)
                return false;
            frame.Position += count;
            return true;
        }
    }
}
