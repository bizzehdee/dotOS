#nullable enable
using DotOS.Interfaces;

namespace DotOS.DisplaySubsystem
{
    /// <summary>One event of a window (#95).</summary>
    internal struct WindowEvent
    {
        public WindowEventKind Kind;
        public KeyCode Code;
        public Modifiers Modifiers;
        public char Character;
        public int X;
        public int Y;
        public byte Button;
    }

    /// <summary>
    /// What waits for an app (#95): a ring, made when the first comes. Moves of the pointer one after the other become one, and so do sizes; when it is full the oldest goes. For one thread at
    /// a time.
    /// </summary>
    internal sealed class WindowEvents
    {
        public const int Capacity = 128;

        private WindowEvent[]? _events;
        private int _head;
        private int _count;

        public void Add(in WindowEvent value)
        {
            _events ??= new WindowEvent[Capacity];
            var last = (_head + _count - 1 + Capacity) % Capacity;
            if (value.Kind is WindowEventKind.PointerMove or WindowEventKind.ResizeWanted && _count != 0 && _events[last].Kind == value.Kind)
            {
                _events[last] = value;
                return;
            }

            if (_count == Capacity)
            {
                _head = (_head + 1) % Capacity;
                _count--;
            }

            _events[(_head + _count) % Capacity] = value;
            _count++;
        }

        public bool TryTake(out WindowEvent value)
        {
            value = default;
            if (_events == null || _count == 0)
                return false;
            value = _events[_head];
            _head = (_head + 1) % Capacity;
            _count--;
            return true;
        }
    }
}
