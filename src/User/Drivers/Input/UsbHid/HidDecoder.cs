#nullable enable
using System;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Usb.Hid
{
    /// <summary>
    /// Reports to events (#83). A report says how things are, and Input is told what has changed. A device can say it in several reports, so
    /// what is held is kept for each: a key is down as long as one of them has it.
    /// </summary>
    internal sealed class HidDecoder
    {
        private const int KeyWords = 256 / 32;
        private const uint FirstKey = 4;
        private const uint FirstModifier = 0xE0;
        private const uint LastKey = 0xE7;
        private const uint ButtonCount = 5;
        private const long PositionRange = 32767;

        private readonly HidLayout _layout;
        private readonly IInput _input;
        private readonly Held?[] _held = new Held?[256];        // for each report
        private readonly uint[] _keys = new uint[KeyWords];     // as Input knows them
        private uint _buttons;

        public HidDecoder(HidLayout layout, IInput input)
        {
            _layout = layout;
            _input = input;
        }

        /// <summary>One that is not known, or shorter than it should be, says nothing.</summary>
        public void Take(ReadOnlySpan<byte> report)
        {
            if (report.Length == 0)
                return;
            var id = _layout.HasIds ? report[0] : (byte)0;
            var bytes = _layout.BytesOf(id);
            if (bytes == 0 || report.Length < bytes)
                return;
            var now = new Held();
            var motion = new Motion();
            var isTooMany = false;
            foreach (var field in _layout.Fields)
            {
                if (field.Report != id)
                    continue;
                for (var i = 0; i < field.Count; i++)
                {
                    var value = field.Read(report, i);
                    if (field.IsArray)
                    {
                        var usage = field.Allows(value) ? field.Named(value - field.Minimum) : 0;
                        isTooMany |= HidUsage.PageOf(usage) == HidUsage.KeyPage && HidUsage.NumberOf(usage) is >= HidUsage.FirstKeyError and <= HidUsage.LastKeyError;
                        now.Add(usage);
                    }
                    else if (HidUsage.PageOf(field.Of(i)) is HidUsage.KeyPage or HidUsage.ButtonPage)
                    {
                        if (value != 0)
                            now.Add(field.Of(i));
                    }
                    else
                    {
                        motion.Add(field, field.Of(i), value);
                    }
                }
            }

            // Which are down it cannot say, but the modifiers are still right (appendix C).
            if (isTooMany && _held[id] is Held before)
                now.KeepKeys(before);
            _held[id] = now;
            motion.Tell(_input);
            Tell();
        }

        /// <summary>Nothing is held any more: the device is gone, or what it does is not known.</summary>
        public void Release()
        {
            for (var i = 0; i < _held.Length; i++)
                _held[i] = null;
            Tell();
        }

        // Releases first, and modifiers before the keys that they are for.
        private void Tell()
        {
            var keys = new uint[KeyWords];
            uint buttons = 0;
            foreach (var held in _held)
            {
                for (var i = 0; held != null && i < KeyWords; i++)
                    keys[i] |= held.Keys[i];
                buttons |= held?.Buttons ?? 0;
            }

            TellKeys(keys, FirstKey, FirstModifier - 1, isDown: false);
            TellKeys(keys, FirstModifier, LastKey, isDown: false);
            TellKeys(keys, FirstModifier, LastKey, isDown: true);
            TellKeys(keys, FirstKey, FirstModifier - 1, isDown: true);
            keys.AsSpan().CopyTo(_keys);
            for (var button = 0; button < ButtonCount; button++)
            {
                if (((buttons ^ _buttons) >> button & 1) != 0)
                    _input.Button((byte)button, (buttons >> button & 1) != 0);
            }

            _buttons = buttons;
        }

        private void TellKeys(uint[] keys, uint first, uint last, bool isDown)
        {
            for (var key = first; key <= last; key++)
            {
                var isNow = (keys[key / 32] >> (int)(key % 32) & 1) != 0;
                var was = (_keys[key / 32] >> (int)(key % 32) & 1) != 0;
                if (isNow != was && isNow == isDown)
                    _input.Key((KeyCode)key, isDown);
            }
        }

        // What one report says is down.
        private sealed class Held
        {
            public uint[] Keys { get; } = new uint[KeyWords];

            public uint Buttons { get; private set; }

            public void Add(uint usage)
            {
                var number = HidUsage.NumberOf(usage);
                if (HidUsage.PageOf(usage) == HidUsage.KeyPage && number is >= FirstKey and <= LastKey)
                    Keys[number / 32] |= 1u << (int)(number % 32);
                else if (HidUsage.PageOf(usage) == HidUsage.ButtonPage && number is >= 1 and <= ButtonCount)
                    Buttons |= 1u << (int)(number - 1);
            }

            // The modifiers are in the last word.
            public void KeepKeys(Held before)
            {
                for (var i = 0; i < KeyWords - 1; i++)
                    Keys[i] = before.Keys[i];
            }
        }

        // What one report says has moved.
        private struct Motion
        {
            private long _dx;
            private long _dy;
            private long _wheel;
            private long _pan;
            private long _x;
            private long _y;
            private bool _hasX;
            private bool _hasY;

            public void Add(HidField field, uint usage, long value)
            {
                // One outside its range says that there is nothing to say (§5.10).
                if (!field.Allows(value))
                    return;
                if (!field.IsRelative)
                {
                    if (field.Maximum <= field.Minimum || usage is not (HidUsage.X or HidUsage.Y))
                        return;
                    var scaled = (value - field.Minimum) * PositionRange / (field.Maximum - field.Minimum);
                    _x = usage == HidUsage.X ? scaled : _x;
                    _y = usage == HidUsage.Y ? scaled : _y;
                    _hasX |= usage == HidUsage.X;
                    _hasY |= usage == HidUsage.Y;
                    return;
                }

                switch (usage)
                {
                    case HidUsage.X:
                        _dx += value;
                        break;
                    case HidUsage.Y:
                        _dy += value;
                        break;
                    case HidUsage.Wheel:
                        _wheel += value;
                        break;
                    case HidUsage.Pan:
                        _pan += value;
                        break;
                }
            }

            public void Tell(IInput input)
            {
                if (_hasX && _hasY)
                    input.PointerAbsolute((int)_x, (int)_y);
                if (_dx != 0 || _dy != 0)
                    input.PointerMove(Within(_dx), Within(_dy));
                // Away from the user is up for the wheel, and less for Input.
                if (_wheel != 0 || _pan != 0)
                    input.Wheel(Within(_pan), Within(-_wheel));
            }

            private static int Within(long value) => value > int.MaxValue ? int.MaxValue : value < -int.MaxValue ? -int.MaxValue : (int)value;
        }
    }
}
