#nullable enable
using System;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>Mutexes, events, time, <c>Notify</c>, and the operators that load and unload tables.</summary>
    internal sealed partial class AmlEvaluation
    {
        private const uint Forever = 0xFFFF;
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private bool Synchronisation(AmlFrame frame, int opcode, out AmlObject? result)
        {
            result = null;
            switch (opcode)
            {
                case AmlOp.Acquire:
                    if (TryObject<AmlMutex>(frame, out var wanted) && TryBytes(frame, 2, out var patience) && Take(wanted!, (uint)patience, out var busy))
                        result = Truth(busy);
                    return true;
                case AmlOp.Release:
                    if (TryObject<AmlMutex>(frame, out var held) && TryRelease(held!))
                        result = AmlNothing.Instance;
                    return true;
                case AmlOp.Signal:
                    if (TryObject<AmlEvent>(frame, out var signalled))
                    {
                        signalled!.Count++;
                        result = AmlNothing.Instance;
                    }

                    return true;
                case AmlOp.Reset:
                    if (TryObject<AmlEvent>(frame, out var reset))
                    {
                        reset!.Count = 0;
                        result = AmlNothing.Instance;
                    }

                    return true;
                case AmlOp.Wait:
                    result = Wait(frame);
                    return true;
                case AmlOp.Sleep:
                    if (TryIntegerOperand(frame, out var milliseconds))
                    {
                        Pause((uint)(milliseconds < AmlLimits.SleepMilliseconds ? milliseconds : AmlLimits.SleepMilliseconds));
                        result = IsLate() ? null : AmlNothing.Instance;
                    }

                    return true;
                case AmlOp.Stall:
                    if (!TryIntegerOperand(frame, out var microseconds))
                        return true;
                    if (microseconds > AmlLimits.StallMicroseconds)
                    {
                        Fail(AmlError.OperandValue);
                        return true;
                    }

                    _host.Stall((uint)microseconds);
                    result = AmlNothing.Instance;
                    return true;
                case AmlOp.Notify:
                    result = Notify(frame);
                    return true;
                case AmlOp.Load:
                    result = Load(frame);
                    return true;
                case AmlOp.LoadTable:
                    result = LoadTable(frame);
                    return true;
                case AmlOp.Unload:
                    result = Unload(frame);
                    return true;
                default:
                    return false;
            }
        }

        private bool TryObject<T>(AmlFrame frame, out T? found)
            where T : AmlObject
        {
            var name = SuperName(frame);
            found = Base(name) as T;
            return found != null || (name != null && Fail(AmlError.OperandType) != null);
        }

        // Takes a mutex. False when that is an error; `timedOut` when another evaluation kept it for too long.
        private bool Take(AmlMutex mutex, uint milliseconds, out bool timedOut, bool ignoreLevel = false)
        {
            timedOut = false;
            if (!ignoreLevel && mutex.SyncLevel < _syncLevel)
                return Fail(AmlError.MutexOrder) != null;
            var start = _host.Nanoseconds;
            // The global lock is also the firmware's (#66).
            while (mutex.Owner != this && (mutex.Owner != null || (mutex == _interpreter.GlobalLock && !_host.TryTakeLock())))
            {
                if (IsLate())
                    return false;
                if (milliseconds < Forever && _host.Nanoseconds - start >= milliseconds * NanosecondsPerMillisecond)
                {
                    timedOut = true;
                    return true;
                }

                Pause(1);
            }

            if (mutex.Depth++ > 0)
                return true;
            mutex.Owner = this;
            mutex.PreviousLevel = _syncLevel;
            _syncLevel = mutex.SyncLevel > _syncLevel ? mutex.SyncLevel : _syncLevel;
            _held.Add(mutex);
            return true;
        }

        // Release: only its owner may, and only at the level taken last.
        private bool TryRelease(AmlMutex mutex)
        {
            if (mutex.Owner == null)
                return Fail(AmlError.MutexNotAcquired) != null;
            if (mutex.Owner != this)
                return Fail(AmlError.NotOwner) != null;
            if (mutex.SyncLevel != _syncLevel)
                return Fail(AmlError.MutexOrder) != null;
            Drop(mutex);
            return true;
        }

        private void Drop(AmlMutex mutex)
        {
            if (mutex.Owner != this || --mutex.Depth > 0)
                return;
            // Mutexes of one level may be released in any order: the one taken next then goes back to where this one would.
            var at = _held.IndexOf(mutex);
            if (at == _held.Count - 1)
                _syncLevel = mutex.PreviousLevel;
            else
                _held[at + 1].PreviousLevel = mutex.PreviousLevel;
            Free(mutex);
            _held.RemoveAt(at);
        }

        private void Free(AmlMutex mutex)
        {
            mutex.Owner = null;
            if (mutex == _interpreter.GlobalLock)
                _host.GiveLock();
        }

        private AmlObject? Wait(AmlFrame frame)
        {
            if (!TryObject<AmlEvent>(frame, out var awaited) || !TryIntegerOperand(frame, out var milliseconds))
                return null;
            var start = _host.Nanoseconds;
            while (awaited!.Count == 0)
            {
                if (IsLate())
                    return null;
                if (milliseconds < Forever && _host.Nanoseconds - start >= milliseconds * NanosecondsPerMillisecond)
                    return Truth(true);
                Pause(1);
            }

            awaited.Count--;
            return AmlInteger.Zero;
        }

        // Others may evaluate meanwhile.
        private void Pause(uint milliseconds)
        {
            _host.Leave();
            _host.Sleep(milliseconds);
            _host.Enter();
        }

        private AmlObject? Notify(AmlFrame frame)
        {
            var name = SuperName(frame);
            if (name == null || !TryIntegerOperand(frame, out var value))
                return null;
            if (name is AmlSlotReference { Slot: { Value: AmlNodeReference held } })
                name = held;
            if (!(name is AmlNodeReference named) || !(named.Node.Type is AmlType.Device or AmlType.Processor or AmlType.ThermalZone))
                return Fail(AmlError.OperandType);
            _host.Notify(named.Node, value);
            return AmlNothing.Instance;
        }

        // Load: a table in a buffer, a field or a region of memory. It always goes under the root, as ACPICA does it.
        private AmlObject? Load(AmlFrame frame)
        {
            var name = SuperName(frame);
            if (name == null || !TryTarget(frame, out var target))
                return null;
            var source = Base(name);
            if (source is AmlField field)
                source = ReadField(field);
            var data = source is AmlRegion region ? TableIn(region) : (source as AmlBuffer)?.Data;
            if (data == null)
                return Fail(AmlError.OperandType);
            if (!AmlTables.TryLength(data, out var length))
                return Fail(AmlError.BadTable);
            var table = Add(Part(data, 0, length), _names.Root);
            if (table == null)
                return null;
            table.LoadedInto = target is AmlNodeReference named ? named.Node : null;
            return Store(Truth(true), target) ? Truth(true) : null;
        }

        private byte[]? TableIn(AmlRegion region)
        {
            if (region.Space != AmlSpace.SystemMemory || !TryRead(region, AmlTables.HeaderBytes, out var header))
                return null;
            var length = AmlTables.ReadUInt32(header, AmlTables.LengthOffset);
            if (length < AmlTables.HeaderBytes || length > AmlLimits.BufferBytes)
            {
                Fail(AmlError.BadTable);
                return null;
            }

            return TryRead(region, (int)length, out var table) ? table : null;
        }

        private bool TryRead(AmlRegion region, int length, out byte[] data)
        {
            data = new byte[length];
            for (var i = 0; i < length; i++)
            {
                ulong value = 0;
                if (!TryRegion(region, (ulong)i, 1, write: false, ref value))
                    return false;
                data[i] = (byte)value;
            }

            return true;
        }

        private AmlObject? LoadTable(AmlFrame frame)
        {
            var names = new string[5];
            for (var i = 0; i < names.Length; i++)
            {
                if (!TryText(frame, out names[i]))
                    return null;
            }

            var parameter = Operand(frame);
            if (parameter == null)
                return null;
            if (names[0].Length != AmlPath.SegmentBytes)
                return Fail(AmlError.BadTable);
            var data = _host.FindTable(names[0], names[1], names[2]);
            if (data == null)
                return AmlInteger.Zero;
            var root = names[3].Length == 0 ? new AmlNodeReference(_names.Root) : Named(new AmlString(names[3]), frame.Scope);
            if (!(root is AmlNodeReference under))
                return null;
            if (Add(data, under.Node) == null)
                return null;
            // The table may have brought the object that takes the parameter.
            var target = names[4].Length == 0 ? null : Named(new AmlString(names[4]), names[3].Length == 0 ? frame.Scope : under.Node);
            return (names[4].Length == 0 || target != null) && Store(parameter, target) ? Truth(true) : null;
        }

        private AmlTable? Add(byte[] data, AmlNode scope)
        {
            var error = _interpreter.TryAdd(data, out var table);
            if (error != AmlError.None)
            {
                Fail(error);
                return null;
            }

            var loops = _loops;
            _loops = 0;
            var ran = RunTable(table!, scope);
            _loops = loops;
            return ran ? table : null;
        }

        // Takes back what the Load that stored to this name brought.
        private AmlObject? Unload(AmlFrame frame)
        {
            var name = SuperName(frame);
            if (name == null)
                return null;
            var table = name is AmlNodeReference named ? _interpreter.TableLoadedInto(named.Node) : null;
            if (table == null)
                return Fail(AmlError.OperandType);
            _interpreter.Remove(table);
            return Store(AmlInteger.Zero, name) ? AmlNothing.Instance : null;
        }
    }
}
