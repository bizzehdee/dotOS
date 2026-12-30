using DotOS.ConsoleSubsystem;
using DotOS.InputSubsystem;
using DotOS.Interfaces;
using DotOS.Subsystems;
using DotOS.TimeSubsystem;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// The pure parts of the Input, Time and Console subsystems (#56): keymaps, keyboard state, repeat, pointer acceleration,
/// the event queue, the wall clock and the line editor.
/// </summary>
public sealed class SubsystemLogicTests
{
    [Theory]
    [InlineData("us", KeyCode.D2, Modifiers.Shift, '@')]
    [InlineData("uk", KeyCode.D2, Modifiers.Shift, '"')]
    [InlineData("us", KeyCode.D3, Modifiers.Shift, '#')]
    [InlineData("uk", KeyCode.D3, Modifiers.Shift, '£')]
    [InlineData("us", KeyCode.Apostrophe, Modifiers.Shift, '"')]
    [InlineData("uk", KeyCode.Apostrophe, Modifiers.Shift, '@')]
    [InlineData("us", KeyCode.Grave, Modifiers.Shift, '~')]
    [InlineData("uk", KeyCode.Grave, Modifiers.Shift, '¬')]
    [InlineData("uk", KeyCode.NonUsHash, Modifiers.None, '#')]
    [InlineData("uk", KeyCode.NonUsHash, Modifiers.Shift, '~')]
    [InlineData("us", KeyCode.Backslash, Modifiers.Shift, '|')]
    [InlineData("uk", KeyCode.NonUsBackslash, Modifiers.Shift, '|')]
    [InlineData("uk", KeyCode.D4, Modifiers.AltGr, '€')]
    [InlineData("us", KeyCode.D4, Modifiers.AltGr, '\0')]
    [InlineData("us", KeyCode.D0, Modifiers.Shift, ')')]
    [InlineData("us", KeyCode.D9, Modifiers.None, '9')]
    [InlineData("us", KeyCode.A, Modifiers.CapsLock, 'A')]
    [InlineData("us", KeyCode.A, Modifiers.CapsLock | Modifiers.Shift, 'a')]
    [InlineData("us", KeyCode.C, Modifiers.Control, '\u0003')]
    [InlineData("us", KeyCode.D1, Modifiers.Control, '\0')]
    [InlineData("us", KeyCode.A, Modifiers.Alt, '\0')]
    [InlineData("us", KeyCode.Enter, Modifiers.None, '\n')]
    [InlineData("us", KeyCode.F1, Modifiers.None, '\0')]
    public void KeymapsGiveTheLayoutsCharacters(string keymap, KeyCode code, Modifiers modifiers, char expected) =>
        Assert.Equal(expected, Keymaps.Character(keymap, code, modifiers));

    [Fact]
    public void ModifiersCountAcrossSourcesAndLocksToggleOnPress()
    {
        var keyboard = new Keyboard();
        Assert.True(keyboard.Apply(KeyCode.LeftShift, true));
        Assert.True(keyboard.Apply(KeyCode.RightShift, true));
        keyboard.Apply(KeyCode.LeftShift, false);
        Assert.Equal(Modifiers.Shift, keyboard.Modifiers);                 // the other Shift is still held
        keyboard.Apply(KeyCode.RightShift, false);
        keyboard.Apply(KeyCode.RightShift, false);                         // an extra up never goes below none
        Assert.Equal(Modifiers.None, keyboard.Modifiers);

        keyboard.Apply(KeyCode.CapsLock, true);
        keyboard.Apply(KeyCode.CapsLock, false);
        Assert.Equal(Modifiers.CapsLock, keyboard.Modifiers);
        keyboard.Apply(KeyCode.CapsLock, true);
        Assert.Equal(Modifiers.None, keyboard.Modifiers);

        keyboard.Apply(KeyCode.RightAlt, true);
        keyboard.Apply(KeyCode.LeftControl, true);
        Assert.Equal(Modifiers.AltGr | Modifiers.Control, keyboard.Modifiers);
        Assert.False(keyboard.Apply(KeyCode.A, true));
    }

    [Fact]
    public void AHeldKeyRepeatsAfterTheDelayThenAtTheInterval()
    {
        var repeat = new RepeatSchedule();
        repeat.Down(KeyCode.A, givesCharacter: true, now: 1_000);
        Assert.False(repeat.TryTake(1_000 + RepeatSchedule.DelayNanoseconds - 1, out _));
        Assert.True(repeat.TryTake(1_000 + RepeatSchedule.DelayNanoseconds, out var code));
        Assert.Equal(KeyCode.A, code);
        Assert.False(repeat.TryTake(1_000 + RepeatSchedule.DelayNanoseconds + 1, out _));
        Assert.True(repeat.TryTake(1_000 + RepeatSchedule.DelayNanoseconds + RepeatSchedule.IntervalNanoseconds, out _));

        // Far behind: one repeat, not a burst.
        var late = 1_000 + RepeatSchedule.DelayNanoseconds + 50 * RepeatSchedule.IntervalNanoseconds;
        Assert.True(repeat.TryTake(late, out _));
        Assert.False(repeat.TryTake(late, out _));

        repeat.Up(KeyCode.B);
        Assert.NotEqual(0UL, repeat.Due);
        repeat.Up(KeyCode.A);
        Assert.Equal(0UL, repeat.Due);

        repeat.Down(KeyCode.F1, givesCharacter: false, now: 0);
        Assert.Equal(0UL, repeat.Due);
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(5, 10)]
    [InlineData(-4, -4)]
    [InlineData(-6, -12)]
    [InlineData(0, 0)]
    public void PointerMotionDoublesPastTheThreshold(int delta, int expected) => Assert.Equal(expected, PointerAcceleration.Apply(delta));

    /// <summary>What the owner chose (#99), and nothing of a slow hand is lost.</summary>
    [Fact]
    public void ThePointerGoesAsFarAsTheOwnerSays()
    {
        var speed = new PointerSpeed();
        Assert.Equal((3, -20), (speed.X(3), speed.Y(-10)));
        Assert.True(speed.Use(50));
        Assert.Equal([0, 1, 0, 1], Enumerable.Range(0, 4).Select(_ => speed.X(1)));
        // Half a step to the right is not one to the left.
        Assert.Equal([0, 0, -1], new[] { 1, -1, -1 }.Select(speed.X));
        Assert.Equal(-3, speed.Y(-6 / 2 * 2) / 2);
        Assert.True(speed.Use(300));
        Assert.Equal((6, 60), (speed.X(2), speed.Y(10)));
        Assert.True(speed.X(int.MaxValue) > 0 && speed.X(int.MinValue) < 0);
        Assert.False(speed.Use(0) || speed.Use(-100) || speed.Use(5000));
        Assert.Equal(3, speed.X(1));
    }

    [Fact]
    public void AFullQueueDropsTheOldestAndCountsIt()
    {
        var queue = new EventQueue();
        for (var i = 0; i < EventQueue.Capacity + 10; i++)
            queue.Add(new InputEvent { Kind = InputEventKind.Wheel, X = i });
        Assert.Equal(EventQueue.Capacity, queue.Count);
        Assert.Equal(10UL, queue.Dropped);
        Assert.True(queue.TryTake(out var oldest));
        Assert.Equal(10, oldest.X);
        while (queue.TryTake(out _))
        {
        }

        Assert.False(queue.TryTake(out _));
    }

    [Fact]
    public void ASeedSetsTheWallClockOnlyUntilAClockDoes()
    {
        var clock = new WallClock();
        Assert.True(clock.TrySeed(1_000, 10, out var applied));
        Assert.True(applied && clock.IsSet && !clock.FromClock);
        Assert.True(clock.TrySet(5_000, 20));
        Assert.True(clock.FromClock);

        Assert.True(clock.TrySeed(9_000, 30, out applied));
        Assert.False(applied);                                                     // the clock's reading wins
        Assert.True(clock.TryRead(30, out var now));
        Assert.Equal(5_010UL, now);
        Assert.False(clock.TrySeed(5, 30, out _));                                 // before boot
    }

    [Fact]
    public void TheNetworkMovesAClockByADayAtMost()
    {
        const ulong Day = WallClock.MostFromClock;
        var clock = new WallClock();
        Assert.True(clock.TrySet(100 * Day, 0));
        Assert.True(clock.TrySetFromNetwork(101 * Day, 0));
        Assert.True(clock.FromNetwork && clock.TryRead(0, out var now) && now == 101 * Day);
        Assert.False(clock.TrySetFromNetwork(101 * Day + 1, 0));            // not by one day after the other
        Assert.False(clock.TrySetFromNetwork(99 * Day - 1, 0));
        Assert.True(clock.TryRead(0, out now) && now == 101 * Day);
        Assert.True(clock.TrySetFromNetwork(99 * Day, 0));
        Assert.True(clock.TryRead(0, out now) && now == 99 * Day);

        // A driver that starts again says what the clock shows; the network's time stays while it is near.
        Assert.True(clock.TrySet(100 * Day + 5, 5));
        Assert.True(clock.FromNetwork && clock.TryRead(5, out now) && now == 99 * Day + 5);
        Assert.True(clock.TrySet(200 * Day, 5));
        Assert.True(!clock.FromNetwork && clock.TryRead(5, out now) && now == 200 * Day);
    }

    [Fact]
    public void WithoutAClockTheNetworkSetsAnyTime()
    {
        var clock = new WallClock();
        Assert.True(clock.TrySeed(5_000, 0, out _));
        Assert.False(clock.TrySetFromNetwork(5, 10));                       // before boot
        Assert.True(clock.TrySetFromNetwork(1_000 * WallClock.MostFromClock, 10));
        Assert.True(clock.TrySeed(6_000, 0, out var applied) && !applied && clock.FromNetwork);

        // A clock that comes late and is far off counts for more.
        Assert.True(clock.TrySet(100 * WallClock.MostFromClock, 20));
        Assert.True(!clock.FromNetwork && clock.TryRead(20, out var now) && now == 100 * WallClock.MostFromClock);
    }

    [Fact]
    public void TheWallClockFollowsMonotonicTimeOnceSet()
    {
        var clock = new WallClock();
        Assert.False(clock.TryRead(5, out _));
        Assert.False(clock.TrySet(3, 5));                                    // before boot: refused
        Assert.True(clock.TrySet(1_000_000, 100));
        Assert.True(clock.TryRead(150, out var now));
        Assert.Equal(1_000_050UL, now);
    }

    [Fact]
    public void TheLineEditorEditsAndEndsLines()
    {
        var editor = new LineEditor();
        Assert.Null(editor.Feed('a'));
        Assert.Null(editor.Feed('x'));
        Assert.Null(editor.Feed('\b'));
        Assert.True(editor.Changed);
        Assert.Null(editor.Feed('\t'));                                     // other control characters are ignored
        Assert.False(editor.Changed);
        Assert.Null(editor.Feed('b'));
        Assert.Equal("ab", editor.Feed('\n'));
        Assert.Equal(string.Empty, editor.Feed('\n'));
        Assert.Null(editor.Feed('\b'));                                     // nothing to remove, so no echo to erase a prompt with
        Assert.False(editor.Changed);
        for (var i = 0; i < LineEditor.MaxLength + 5; i++)
            editor.Feed('z');
        Assert.False(editor.Changed);                                       // full
        Assert.Equal(LineEditor.MaxLength, editor.Feed('\n')!.Length);
    }

    /// <summary>What a serial terminal sends (#149), as the characters a keyboard would give.</summary>
    [Theory]
    [InlineData("time\r", "time\n")]
    [InlineData("a\r\nb\n\nc", "a\nb\n\nc")]                  // CR LF is one Enter
    [InlineData("\r\r", "\n\n")]
    [InlineData("ab\u007Fc\b", "ab\bc\b")]
    [InlineData("x\u001b[Ay", "xy")]                           // an arrow
    [InlineData("x\u001b[15~y", "xy")]                         // a function key
    [InlineData("x\u001bOPy", "xy")]
    [InlineData("x\u001by1", "x1")]                            // Alt and y must not become a y
    [InlineData("\u0003\t\0q\u00e9", "q")]                    // other control characters, and what is not ASCII
    public void SerialBytesBecomeKeys(string sent, string typed)
    {
        var keys = new SerialKeys();
        var got = new System.Text.StringBuilder();
        foreach (var value in System.Text.Encoding.Latin1.GetBytes(sent))
        {
            if (keys.Feed(value, out var character))
                got.Append(character);
        }

        Assert.Equal(typed, got.ToString());
    }
}
