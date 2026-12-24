#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;

namespace DotKernel.AcpiSubsystem.Sleep
{
    /// <summary>The states S1 to S5 that the firmware offers, read once, and its methods around a sleep (#68; ACPI 6.x, "Waking and Sleeping").</summary>
    internal sealed class SleepStates
    {
        public const byte First = 1;
        public const byte PowerOff = 5;

        private const byte SavedToDisk = 4;

        // What \_SI._SST is told (ACPI 6.x, "_SST").
        private const ulong IndicatorOff = 0;
        private const ulong IndicatorWorking = 1;
        private const ulong IndicatorWaking = 2;
        private const ulong IndicatorSleeping = 3;
        private const ulong IndicatorSaved = 4;

        private readonly AmlInterpreter _interpreter;
        private readonly Action<string> _log;
        private readonly bool[] _isOffered = new bool[PowerOff + 1];
        private readonly SleepType[] _types = new SleepType[PowerOff + 1];

        /// <param name="tables">The definition blocks, for the search when <c>\_S5</c> does not work.</param>
        public SleepStates(AmlInterpreter interpreter, List<byte[]> tables, Action<string> log)
        {
            _interpreter = interpreter;
            _log = log;
            var text = string.Empty;
            for (var state = First; state <= PowerOff; state++)
            {
                _isOffered[state] = TryEvaluate(state, out _types[state]);
                var isSearched = !_isOffered[state] && state == PowerOff && TrySearch(tables, out _types[state]);
                _isOffered[state] |= isSearched;
                if (_isOffered[state])
                    text += " S" + Text(state) + " " + Text(_types[state].A) + "/" + Text(_types[state].B) + (isSearched ? " (found without running its code)" : string.Empty);
            }

            log(text.Length == 0 ? "the firmware offers no sleep states" : "the firmware's sleep states:" + text);
        }

        /// <summary><see cref="Status.NotFound"/> for a state that is not offered.</summary>
        public Status Type(byte state, out SleepType type)
        {
            type = default;
            if (state is < First or > PowerOff)
                return Status.InvalidArgument;
            type = _types[state];
            return _isOffered[state] ? Status.Ok : Status.NotFound;
        }

        /// <summary><see cref="Status.WrongType"/> when the firmware's method failed; the caller decides whether to go on.</summary>
        public Status Prepare(byte state)
        {
            var status = Type(state, out _);
            if (status != Status.Ok)
                return status;
            var isDone = Run("\\_PTS", state);
            Run("\\_SI._SST", state == PowerOff ? IndicatorOff : state == SavedToDisk ? IndicatorSaved : IndicatorSleeping);
            return isDone ? Status.Ok : Status.WrongType;
        }

        public Status Woke(byte state)
        {
            var status = Type(state, out _);
            if (status != Status.Ok)
                return status;
            Run("\\_SI._SST", IndicatorWaking);
            var isDone = Run("\\_WAK", state);
            Run("\\_SI._SST", IndicatorWorking);
            return isDone ? Status.Ok : Status.WrongType;
        }

        private static string Text(byte value) => ((ulong)value).ToString();

        private bool TryEvaluate(byte state, out SleepType type)
        {
            type = default;
            var name = "\\_S" + Text(state);
            var node = _interpreter.Find(name);
            if (node == null)
                return false;
            var result = _interpreter.Evaluate(node);
            if (result.Value is AmlPackage { Elements: { Length: > 0 } } package && _interpreter.Element(package, 0).Value is AmlInteger a)
            {
                if (package.Elements.Length == 1 ? SleepType.TryMakeFromOne(a.Value, out type)
                    : _interpreter.Element(package, 1).Value is AmlInteger b && SleepType.TryMake(a.Value, b.Value, out type))
                    return true;
            }

            _log(name + (result.Error == AmlError.None ? " makes no sense" : " failed: " + AmlErrors.Describe(result.Error)));
            return false;
        }

        private static bool TrySearch(List<byte[]> tables, out SleepType type)
        {
            foreach (var table in tables)
            {
                if (PowerOffSearch.TryFind(table, out type))
                    return true;
            }

            type = default;
            return false;
        }

        // True without such a method: each is optional.
        private bool Run(string path, ulong argument)
        {
            var method = _interpreter.Find(path);
            if (method == null)
                return true;
            var result = _interpreter.Evaluate(method, new AmlInteger(argument));
            if (result.Error == AmlError.None)
                return true;
            _log(path + " failed: " + AmlErrors.Describe(result.Error));
            return false;
        }
    }
}
