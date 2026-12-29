using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Input subsystem (#56, plan §9): sources (keyboard and pointer drivers) feed it raw events; it tracks modifiers and
    /// locks, turns keys into characters through the keymap, repeats held keys, accelerates relative pointer motion, and
    /// queues one merged stream for each subscriber (Console, and later Display). Calls need the role
    /// (<see cref="ServiceRoles"/>) their group names.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IInput
    {
        public const ushort Protocol = 0x0004;

        /// <summary>Source: a key went down or up.</summary>
        [IpcMethod(1)]
        Status Key(KeyCode code, bool down);

        /// <summary>Source: relative pointer motion.</summary>
        [IpcMethod(2)]
        Status PointerMove(int dx, int dy);

        /// <summary>Source: an absolute pointer position (a tablet, or QEMU's usb-tablet), from 0 to 32767 across the whole surface, passed on unchanged.</summary>
        [IpcMethod(3)]
        Status PointerAbsolute(int x, int y);

        /// <summary>Source: pointer button <paramref name="button"/> (0 left, 1 right, 2 middle, 3 and 4 the side buttons) went down or up.</summary>
        [IpcMethod(4)]
        Status Button(byte button, bool down);

        /// <summary>Source: wheel steps; a positive <paramref name="dy"/> scrolls down (towards the user), a positive <paramref name="dx"/> right.</summary>
        [IpcMethod(5)]
        Status Wheel(int dx, int dy);

        /// <summary>Subscriber: a new queue of every later event; bit 1 of <paramref name="ready"/> is signalled when it fills.</summary>
        [IpcMethod(6)]
        Status Subscribe(Notification ready, out ulong subscription);

        /// <summary>
        /// Subscriber: the oldest queued event, taken; <see cref="Status.WouldBlock"/> when none. <paramref name="character"/>
        /// is the key's character under the keymap and modifiers, or 0; x and y carry pointer and wheel values.
        /// </summary>
        [IpcMethod(7)]
        Status Next(ulong subscription, out InputEventKind kind, out KeyCode code, out Modifiers modifiers, out char character,
            out int x, out int y, out byte button);

        /// <summary>Subscriber: how many events its full queue has dropped, oldest first.</summary>
        [IpcMethod(8)]
        Status Dropped(ulong subscription, out ulong count);

        [IpcMethod(9)]
        Status Unsubscribe(ulong subscription);

        /// <summary>Admin: the keymap, <c>us</c> or <c>uk</c>.</summary>
        [IpcMethod(10)]
        Status SetKeymap(string name);

        /// <summary>
        /// Admin (#94): Display runs, or no longer does. While it does, only it gets events (<see cref="ServiceRoles.Display"/>), and what comes before it has subscribed
        /// is dropped: a key may be meant for a window. When it does not, its subscriptions end and every other subscriber gets events again.
        /// </summary>
        [IpcMethod(11)]
        Status SetDisplay(bool isRunning);
    }
}
