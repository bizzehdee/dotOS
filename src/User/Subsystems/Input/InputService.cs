using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.InputSubsystem
{
    /// <summary>
    /// <see cref="IInput"/> (#56). Sources' events update one <see cref="Keyboard"/>, get their character from the keymap,
    /// and go to every subscriber's <see cref="EventQueue"/>, whose ready notification is then signalled. A thread repeats
    /// the held key (<see cref="RepeatSchedule"/>), woken early by each key event. Each call checks its role
    /// (<see cref="ServiceRoles"/>); a subscription answers only the badge that made it. While Display runs only it gets events (#94).
    /// </summary>
    internal sealed class InputService : IInput
    {
        private const int MaxSubscribers = 16;
        private const int SlotBits = 16;
        private const ulong ReadyBit = 1;
        private const ulong WakeBit = 1;

        private static Lock s_lock;

        private readonly Keyboard _keyboard = new Keyboard();
        private readonly RepeatSchedule _repeat = new RepeatSchedule();
        private readonly Subscription[] _subscribers = new Subscription[MaxSubscribers];
        private readonly Notification _wake;
        private readonly PointerSpeed _speed = new PointerSpeed();
        private string _keymap = Keymaps.Us;
        private bool _hasDisplay;
        // Starts from the boot time this instance started at, not 0 (#58): a restarted Input on the same endpoint must not
        // give a new subscriber an id an old one still holds, since subscribers of one role share a badge.
        private ulong _generation = Clock.MonotonicNanoseconds >> 10;

        private InputService(Notification wake) => _wake = wake;

        /// <summary>The service with its repeat thread running; null when no notification can be made for it.</summary>
        public static InputService TryCreate()
        {
            var wake = Notification.Create(out var status);
            if (status != Status.Ok)
                return null;
            var service = new InputService(wake);
            Thread.Start(service.Repeat);
            return service;
        }

        public Status Key(KeyCode code, bool down)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Source))
                return Status.MissingRights;
            var now = Now();
            s_lock.Enter();
            var isModifier = _keyboard.Apply(code, down);
            var modifiers = _keyboard.Modifiers;
            var character = down ? Keymaps.Character(_keymap, code, modifiers) : '\0';
            if (down && !isModifier)
                _repeat.Down(code, character != '\0', now);
            else if (!down)
                _repeat.Up(code);
            Publish(new InputEvent { Kind = down ? InputEventKind.KeyDown : InputEventKind.KeyUp, Code = code, Modifiers = modifiers, Character = character });
            s_lock.Exit();
            _wake.Signal(WakeBit);
            return Status.Ok;
        }

        public Status PointerMove(int dx, int dy) => Pointer(new InputEvent { Kind = InputEventKind.PointerMove, X = dx, Y = dy });

        public Status PointerAbsolute(int x, int y) => Pointer(new InputEvent { Kind = InputEventKind.PointerAbsolute, X = x, Y = y });

        public Status Button(byte button, bool down) =>
            Pointer(new InputEvent { Kind = InputEventKind.Button, Button = button, Y = down ? 1 : 0 });

        public Status Wheel(int dx, int dy) => Pointer(new InputEvent { Kind = InputEventKind.Wheel, X = dx, Y = dy });

        public Status Subscribe(Notification ready, out ulong subscription)
        {
            subscription = 0;
            var owner = IpcServer.CallerBadge;
            if (!ServiceRoles.Has(owner, ServiceRoles.Subscriber))
            {
                ready.Close();
                return Status.MissingRights;
            }

            s_lock.Enter();
            var slot = -1;
            for (var i = 0; i < MaxSubscribers && slot < 0; i++)
            {
                if (_subscribers[i] == null)
                    slot = i;
            }

            if (slot >= 0)
            {
                _generation++;
                subscription = (_generation << SlotBits) | (uint)(slot + 1);
                _subscribers[slot] = new Subscription(subscription, owner, ready);
            }

            s_lock.Exit();
            if (slot >= 0)
                return Status.Ok;
            ready.Close();
            return Status.QuotaExceeded;
        }

        public Status Next(ulong subscription, out InputEventKind kind, out KeyCode code, out Modifiers modifiers, out char character,
            out int x, out int y, out byte button)
        {
            s_lock.Enter();
            var found = Find(subscription);
            var value = default(InputEvent);
            var status = found == null ? Status.InvalidArgument : found.Queue.TryTake(out value) ? Status.Ok : Status.WouldBlock;
            s_lock.Exit();
            kind = value.Kind;
            code = value.Code;
            modifiers = value.Modifiers;
            character = value.Character;
            x = value.X;
            y = value.Y;
            button = value.Button;
            return status;
        }

        public Status Dropped(ulong subscription, out ulong count)
        {
            s_lock.Enter();
            var found = Find(subscription);
            count = found?.Queue.Dropped ?? 0;
            s_lock.Exit();
            return found == null ? Status.InvalidArgument : Status.Ok;
        }

        public Status Unsubscribe(ulong subscription)
        {
            s_lock.Enter();
            var found = Find(subscription);
            if (found != null)
                _subscribers[(int)(subscription & ((1UL << SlotBits) - 1)) - 1] = null;
            s_lock.Exit();
            if (found == null)
                return Status.InvalidArgument;
            found.Ready.Close();
            return Status.Ok;
        }

        /// <summary>The keymap Input's Config section names (#60), as the owner set it.</summary>
        public bool UseKeymap(string name)
        {
            if (!Keymaps.IsKnown(name))
                return false;
            s_lock.Enter();
            _keymap = name;
            s_lock.Exit();
            return true;
        }

        /// <summary>The percentage that Input's section names (#99).</summary>
        public bool UseSpeed(int percent)
        {
            s_lock.Enter();
            var isGood = _speed.Use(percent);
            s_lock.Exit();
            return isGood;
        }

        public Status SetKeymap(string name)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            if (!Keymaps.IsKnown(name))
                return Status.NotFound;
            s_lock.Enter();
            _keymap = name;
            s_lock.Exit();
            return Status.Ok;
        }

        public Status SetDisplay(bool isRunning)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                return Status.MissingRights;
            s_lock.Enter();
            _hasDisplay = isRunning;
            for (var i = 0; i < MaxSubscribers && !isRunning; i++)
            {
                if (_subscribers[i] == null || !ServiceRoles.Has(_subscribers[i].Owner, ServiceRoles.Display))
                    continue;
                _subscribers[i].Ready.Close();
                _subscribers[i] = null;
            }

            s_lock.Exit();
            return Status.Ok;
        }

        private Status Pointer(in InputEvent value)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Source))
                return Status.MissingRights;
            s_lock.Enter();
            var withModifiers = value;
            withModifiers.Modifiers = _keyboard.Modifiers;
            if (value.Kind == InputEventKind.PointerMove)
            {
                withModifiers.X = _speed.X(value.X);
                withModifiers.Y = _speed.Y(value.Y);
            }

            Publish(withModifiers);
            s_lock.Exit();
            return Status.Ok;
        }

        // The repeat thread: sleeps until the next repeat is due (or a key event wakes it), then sends what is due.
        private void Repeat()
        {
            while (true)
            {
                s_lock.Enter();
                var due = _repeat.Due;
                s_lock.Exit();
                var now = Now();
                if (due == 0 || due > now)
                {
                    var status = _wake.Wait(due == 0 ? 0 : due - now, out _);
                    if (status != Status.Ok && status != Status.TimedOut)
                        return;
                }

                s_lock.Enter();
                if (_repeat.TryTake(Now(), out var code))
                {
                    var modifiers = _keyboard.Modifiers;
                    Publish(new InputEvent
                    {
                        Kind = InputEventKind.KeyRepeat, Code = code, Modifiers = modifiers, Character = Keymaps.Character(_keymap, code, modifiers),
                    });
                }

                s_lock.Exit();
            }
        }

        // Under the lock: the event into every queue, then each subscriber told.
        private void Publish(in InputEvent value)
        {
            for (var i = 0; i < MaxSubscribers; i++)
            {
                var subscriber = _subscribers[i];
                if (subscriber == null || (_hasDisplay && !ServiceRoles.Has(subscriber.Owner, ServiceRoles.Display)))
                    continue;
                subscriber.Queue.Add(value);
                subscriber.Ready.Signal(ReadyBit);
            }
        }

        // Under the lock: the subscription `id` names, if the caller made it.
        private Subscription Find(ulong id)
        {
            var slot = (long)(id & ((1UL << SlotBits) - 1)) - 1;
            if (slot < 0 || slot >= MaxSubscribers)
                return null;
            var subscriber = _subscribers[slot];
            return subscriber != null && subscriber.Id == id && subscriber.Owner == IpcServer.CallerBadge ? subscriber : null;
        }

        private static ulong Now() => Clock.MonotonicNanoseconds;

        private sealed class Subscription
        {
            public Subscription(ulong id, ulong owner, Notification ready)
            {
                Id = id;
                Owner = owner;
                Ready = ready;
            }

            public ulong Id { get; }

            public ulong Owner { get; }

            public Notification Ready { get; }

            public EventQueue Queue { get; } = new EventQueue();
        }
    }
}
