using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.SubsystemTests
{
    /// <summary>
    /// Input (#56), as a source and a subscriber at once: characters under the US and UK keymaps with Shift, AltGr and Caps
    /// Lock, repeat after the delay and none after the key comes up, pointer acceleration, and a queue that overflows.
    /// </summary>
    internal static class InputTests
    {
        private const ulong ReadyBit = 1;

        public static bool Run(InputProxy input)
        {
            var ready = Notification.Create(out _);
            var ok = Program.Check(input.Subscribe(ready.ForSignalling(out _), out var subscription) == Status.Ok, "Input refused a subscription");
            if (!ok)
                return false;

            ok &= Program.Check(input.SetKeymap("us") == Status.Ok, "the US keymap was refused");
            ok &= Expect(input, subscription, KeyCode.D2, KeyCode.LeftShift, '@', "US Shift+2");
            ok &= Expect(input, subscription, KeyCode.Apostrophe, KeyCode.LeftShift, '"', "US Shift+'");
            ok &= Program.Check(input.SetKeymap("uk") == Status.Ok, "the UK keymap was refused");
            ok &= Expect(input, subscription, KeyCode.D2, KeyCode.LeftShift, '"', "UK Shift+2");
            ok &= Expect(input, subscription, KeyCode.D3, KeyCode.LeftShift, '£', "UK Shift+3");
            ok &= Expect(input, subscription, KeyCode.Apostrophe, KeyCode.LeftShift, '@', "UK Shift+'");
            ok &= Expect(input, subscription, KeyCode.NonUsHash, KeyCode.None, '#', "UK #");
            ok &= Expect(input, subscription, KeyCode.D4, KeyCode.RightAlt, '€', "UK AltGr+4");
            ok &= Program.Check(input.SetKeymap("xx") == Status.NotFound, "an unknown keymap was taken");
            input.SetKeymap("us");

            // Caps Lock turns letters upper case; Shift turns them back.
            Tap(input, KeyCode.CapsLock);
            Drain(input, subscription);
            ok &= Expect(input, subscription, KeyCode.A, KeyCode.None, 'A', "Caps Lock a");
            ok &= Expect(input, subscription, KeyCode.A, KeyCode.LeftShift, 'a', "Caps Lock Shift+a");
            Tap(input, KeyCode.CapsLock);
            Drain(input, subscription);

            ok &= Repeats(input, subscription);

            // Pointer motion past 4 units doubles; within it, it does not.
            input.PointerMove(2, 10);
            ok &= Program.Check(input.Next(subscription, out var kind, out _, out _, out _, out var x, out var y, out _) == Status.Ok
                && kind == InputEventKind.PointerMove && x == 2 && y == 20, "pointer motion was not accelerated as expected");

            // 300 events into a queue of 256: the oldest 44 are dropped and counted.
            for (var i = 0; i < 150; i++)
                Tap(input, KeyCode.B);
            ok &= Program.Check(input.Dropped(subscription, out var dropped) == Status.Ok && dropped == 44, "the full queue did not drop the oldest 44");
            Drain(input, subscription);
            ok &= Program.Check(input.Unsubscribe(subscription) == Status.Ok && input.Next(subscription, out _, out _, out _, out _, out _, out _, out _) == Status.InvalidArgument,
                "a subscription outlived Unsubscribe");
            if (ok)
                Debug.Print("subsystem-tests: Input gave US and UK characters, Caps Lock, repeat, acceleration and a bounded queue");
            return ok;
        }

        // Held for 700 ms: past the 500 ms delay, repeats come every 33 ms; once up, none.
        private static bool Repeats(InputProxy input, ulong subscription)
        {
            input.Key(KeyCode.C, true);
            Thread.Sleep(700);
            input.Key(KeyCode.C, false);
            var repeats = 0;
            var after = false;
            while (input.Next(subscription, out var kind, out _, out _, out var character, out _, out _, out _) == Status.Ok)
            {
                if (kind == InputEventKind.KeyRepeat && character == 'c' && !after)
                    repeats++;
                else if (kind == InputEventKind.KeyUp)
                    after = true;
                else if (kind == InputEventKind.KeyRepeat)
                    return Program.Check(false, "a repeat came after the key was up");
            }

            Thread.Sleep(100);
            var quiet = input.Next(subscription, out _, out _, out _, out _, out _, out _, out _) == Status.WouldBlock;
            return Program.Check(repeats >= 3, "a held key did not repeat") & Program.Check(quiet, "repeats went on after the key was up");
        }

        // Presses `key`, holding `modifier` (if any), and checks the KeyDown's character.
        private static bool Expect(InputProxy input, ulong subscription, KeyCode key, KeyCode modifier, char expected, string what)
        {
            if (modifier != KeyCode.None)
                input.Key(modifier, true);
            input.Key(key, true);
            input.Key(key, false);
            if (modifier != KeyCode.None)
                input.Key(modifier, false);
            var found = '\0';
            while (input.Next(subscription, out var kind, out var code, out _, out var character, out _, out _, out _) == Status.Ok)
            {
                if (kind == InputEventKind.KeyDown && code == key)
                    found = character;
            }

            return Program.Check(found == expected, what + " gave the wrong character");
        }

        private static void Tap(InputProxy input, KeyCode key)
        {
            input.Key(key, true);
            input.Key(key, false);
        }

        private static void Drain(InputProxy input, ulong subscription)
        {
            while (input.Next(subscription, out _, out _, out _, out _, out _, out _, out _) == Status.Ok)
            {
            }
        }
    }
}
