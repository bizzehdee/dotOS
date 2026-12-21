using DotKernel.Interfaces;

namespace DotKernel.InputSubsystem
{
    // The service sets every field; the host tests, which build this file without the service, set only some.
#pragma warning disable CS0649

    /// <summary>One input event as a subscriber reads it (#56).</summary>
    internal struct InputEvent
    {
        public InputEventKind Kind;
        public KeyCode Code;
        public Modifiers Modifiers;
        public char Character;
        public int X;
        public int Y;
        public byte Button;
    }

#pragma warning restore CS0649

    /// <summary>
    /// A subscriber's queue (#56): a ring of <see cref="Capacity"/> events; once full, each new event drops the oldest and
    /// counts it, so a slow subscriber sees the latest input. Not thread-safe: the Input service holds its lock.
    /// </summary>
    internal sealed class EventQueue
    {
        public const int Capacity = 256;

        private readonly InputEvent[] _events = new InputEvent[Capacity];
        private int _head;
        private int _count;

        public int Count => _count;

        public ulong Dropped { get; private set; }

        public void Add(in InputEvent value)
        {
            if (_count == Capacity)
            {
                _head = (_head + 1) % Capacity;
                _count--;
                Dropped++;
            }

            _events[(_head + _count) % Capacity] = value;
            _count++;
        }

        public bool TryTake(out InputEvent value)
        {
            value = default;
            if (_count == 0)
                return false;
            value = _events[_head];
            _head = (_head + 1) % Capacity;
            _count--;
            return true;
        }
    }
}
