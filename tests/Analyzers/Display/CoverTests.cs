using System.Text;
using DotOS.Abi;
using DotOS.DisplaySubsystem;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Display;

/// <summary>The trusted prompt on the desktop, and the screen lock (#98): who gets what is typed, what counts as an answer, and what does not open the lock.</summary>
[Collection(BlockCollection.Name)]
public sealed class CoverTests : IDisposable
{
    private const int Width = 640;
    private const int Height = 480;
    private const int Cheap = 32;                           // KiB for a hash in these tests

    private readonly ScreenLock _lock = new();
    private readonly Desktop _desktop;
    private readonly Notification _changed = Notification.Create(out _);

    public CoverTests()
    {
        _desktop = new Desktop(new Screen(), new Plain(), _lock);
    }

    public void Dispose() => _desktop.EndAll();

    [Fact]
    public void ThePromptIsReadAndAnswered()
    {
        Open();
        _desktop.SetPrompting(7, "May machines on the local network connect to the app my-app, at TCP 7000? It has asked for that in its manifest, which its signature covers.");
        var text = string.Join(' ', Text().Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("[ dotOS trusted prompt ]", text);
        Assert.Contains("my-app, at TCP 7000?", text);
        Assert.Contains("signature covers.", text);

        // Whoever was typing has not read it yet.
        Assert.False(Press(KeyCode.Y, 'y'));
        Assert.False(Press(KeyCode.Enter, '\n'));
        Assert.False(_desktop.TakeAnswer(out _, out _));
        Wait(1);
        Assert.False(_desktop.TakeAnswer(out _, out _));

        // Enter alone is a no.
        Press(KeyCode.Enter, '\n');
        Assert.True(_desktop.TakeAnswer(out var prompt, out var answer));
        Assert.Equal((7ul, PromptAnswer.No), (prompt, answer));
        Assert.False(_desktop.TakeAnswer(out _, out _));

        // What comes after the answer is none for the next question.
        Press(KeyCode.Y, 'y');
        Press(KeyCode.Enter, '\n');
        _desktop.SetPrompting(8, "And this?");
        Assert.False(_desktop.TakeAnswer(out _, out _));
        Wait(1);
        Press(KeyCode.Tab, '\t');
        Press(KeyCode.Enter, '\n');
        Assert.True(_desktop.TakeAnswer(out prompt, out answer));
        Assert.Equal((8ul, PromptAnswer.Yes), (prompt, answer));
        _desktop.SetPrompting(9, "A third?");
        Wait(1);
        Press(KeyCode.Y, 'y');
        Press(KeyCode.Escape, '\0');
        Assert.True(_desktop.TakeAnswer(out _, out answer));
        Assert.Equal(PromptAnswer.No, answer);
        _desktop.SetPrompting(0, string.Empty);
        Assert.DoesNotContain("dotOS", Text());
    }

    [Fact]
    public void ThePromptIsAnsweredByMouse()
    {
        Open();
        _desktop.SetPrompting(1, "Really?");
        var allow = Place("Allow");
        Click(allow);                                       // too early
        Wait(1);
        Assert.False(_desktop.TakeAnswer(out _, out _));
        // Let go elsewhere, it does not count.
        _desktop.PointerAt(allow.X * 32768 / Width, allow.Y * 32768 / Height, default);
        _desktop.Button(0, true, default);
        _desktop.PointerAt(0, 0, default);
        _desktop.Button(0, false, default);
        Assert.False(_desktop.TakeAnswer(out _, out _));
        Click(allow);
        Assert.True(_desktop.TakeAnswer(out _, out var answer));
        Assert.Equal(PromptAnswer.Yes, answer);
    }

    [Theory]
    [InlineData(KeyCode.O, 'o', PromptAnswer.OnlyThisTime)]
    [InlineData(KeyCode.Y, 'y', PromptAnswer.Yes)]
    [InlineData(KeyCode.N, 'n', PromptAnswer.No)]
    [InlineData(KeyCode.Tab, '\t', PromptAnswer.OnlyThisTime)]
    public void WhatAnAppMayDoCanBeOnlyThisTime(KeyCode key, char letter, PromptAnswer expected)
    {
        Open();
        _desktop.SetPrompting(1, "May it?", canBeOnce: true);
        Assert.Contains("Only this time", Text());
        Wait(1);
        Press(key, letter);
        Press(KeyCode.Enter, '\n');
        Assert.True(_desktop.TakeAnswer(out _, out var answer));
        Assert.Equal(expected, answer);

        // Where it cannot, the letter is none of the answers.
        _desktop.SetPrompting(2, "May it?");
        Assert.DoesNotContain("Only this time", Text());
        Wait(1);
        Press(KeyCode.O, 'o');
        Press(KeyCode.Enter, '\n');
        Assert.True(_desktop.TakeAnswer(out _, out answer));
        Assert.Equal(PromptAnswer.No, answer);
    }

    [Fact]
    public void ALockIsSetAndOpened()
    {
        Open();
        Lock();
        Assert.Equal(LockStep.New, _lock.Step);
        Type("123");
        Assert.Contains("At least 4", Text());
        Type("4");
        Type("4321");
        Assert.Contains("not the same twice", Text());
        Type("1234");
        Assert.DoesNotContain("1234", Text());
        Type("1234");
        var hash = Keep()!;
        Assert.False(_lock.IsCovering);
        Assert.DoesNotContain("1234", hash);

        Lock();
        Assert.Contains("Type your PIN", Text());
        Press(KeyCode.Escape, '\0');
        Press(KeyCode.Enter, '\n');
        Assert.True(_lock.IsCovering);
        Type("12345");
        Assert.False(Compare());
        Assert.Contains("not right", Text());
        Type("1234");
        Assert.True(Compare());
        Assert.False(_lock.IsCovering);

        // Another one, for whoever knows the old one; and then none.
        _desktop.ChangeLock();
        Assert.Equal(LockStep.Old, _lock.Step);
        Type("1234");
        Assert.True(Compare());
        Type("a longer one");
        Type("a longer one");
        Assert.NotEqual(hash, Keep());
        _desktop.ChangeLock();
        Type("a longer one");
        Assert.True(Compare());
        Press(KeyCode.Enter, '\n');
        Assert.Equal(string.Empty, Keep());
        Assert.False(_lock.HasLock);
    }

    [Fact]
    public void GuessingTakesLongerAndLonger()
    {
        _lock.Set(LockHash.Make("1234".ToCharArray(), new byte[16], Cheap)!, 0);
        for (var i = 0; i < ScreenLock.FreeTries; i++)
        {
            Assert.Equal(0, _lock.WaitSeconds);
            Type("0000");
            Assert.False(Compare());
        }

        Assert.Equal(30, _lock.WaitSeconds);
        Assert.Contains("Wait 30 seconds", Text());
        Type("1234");                                       // the right one, too early
        Assert.Null(_lock.TakeWork());
        Wait(30);
        Assert.Equal(0, _lock.WaitSeconds);
        Type("0000");
        Assert.False(Compare());
        Assert.Equal(60, _lock.WaitSeconds);
        for (var i = 0; i < 20; i++)
        {
            Wait(_lock.WaitSeconds);
            Type("0000");
            Assert.False(Compare());
        }

        Assert.Equal(16 * 60, _lock.WaitSeconds);
        Wait(16 * 60);
        Type("1234");
        Assert.True(Compare());
    }

    [Fact]
    public void TheScreenIsCoveredUntilItIsKnownThatThereIsNoLock()
    {
        var window = Window();
        Assert.Contains("Reading the settings", Text());
        Assert.False(Press(KeyCode.A, 'a'));
        Assert.DoesNotContain(Events(window), each => each.Kind == WindowEventKind.KeyDown);
        Open();
        Assert.DoesNotContain("Reading", Text());

        // Known late, it counts at once, also when somebody is choosing one.
        Lock();
        Assert.Equal(LockStep.New, _lock.Step);
        var hash = LockHash.Make("1234".ToCharArray(), new byte[16], Cheap)!;
        _lock.Set(hash, 0);
        Assert.Equal(LockStep.Unlock, _lock.Step);
        // And what a Config says that was started again does not open it.
        _lock.Set(string.Empty, 0);
        _desktop.LockChanged();
        Assert.True(_lock.HasLock);
        Assert.Contains("Type your PIN", Text());
        // Nor does another screen.
        Assert.True(new ScreenLockOn(_lock).IsCovered);
    }

    [Fact]
    public void ALockedScreenShowsAndAnswersNoPrompt()
    {
        Open(LockHash.Make("1234".ToCharArray(), new byte[16], Cheap)!);
        _desktop.SetPrompting(3, "May the secret app do it?");
        Assert.DoesNotContain("secret", Text());
        Wait(2);
        Press(KeyCode.Y, 'y');
        Press(KeyCode.Enter, '\n');
        Assert.False(_desktop.TakeAnswer(out _, out _));
        Assert.False(Compare());                            // it was a try at the lock
        Type("1234");
        Assert.True(Compare());
        Assert.Contains("secret", Text());
        // It has just come for whoever opened the lock.
        Press(KeyCode.Y, 'y');
        Press(KeyCode.Enter, '\n');
        Assert.False(_desktop.TakeAnswer(out _, out _));
    }

    [Fact]
    public void WithoutInputItIsLocked()
    {
        _lock.Set(string.Empty, 10);
        Wait(3600);
        Assert.False(_lock.IsCovering);                     // there is no lock
        Lock();
        Type("1234");
        Type("1234");
        Keep();
        Wait(599);
        Press(KeyCode.A, 'a');
        Wait(599);
        _desktop.PointerBy(1, 0, default);
        Wait(599);
        Assert.False(_lock.IsCovering);
        Wait(2);
        Assert.Equal(LockStep.Unlock, _lock.Step);
        // Somebody left while choosing another one.
        Type("1234");
        Compare();
        _desktop.ChangeLock();
        Type("1234");
        Compare();
        Assert.Equal(LockStep.New, _lock.Step);
        Wait(601);
        Assert.Equal(LockStep.Unlock, _lock.Step);
    }

    [Fact]
    public void NothingTypedAtTheLockReachesAWindow()
    {
        Open();
        _desktop.AsDesktop(_changed.ForSignalling(out _));
        var window = Window();
        Events(window);
        Press(KeyCode.A, 'a');
        Assert.Contains(Events(window), each => each.Character == 'a');
        Lock();
        Type("hunter2");
        Type("hunter2");
        Keep();
        var seen = Events(window);
        Assert.Equal([WindowEventKind.FocusLost, WindowEventKind.FocusGained], seen.Select(each => each.Kind).Where(kind => kind is WindowEventKind.FocusLost or WindowEventKind.FocusGained));
        Assert.DoesNotContain(seen, each => each.Kind is WindowEventKind.KeyDown or WindowEventKind.KeyUp or WindowEventKind.KeyRepeat);
        // The system's keys do nothing at the lock.
        Lock();
        _desktop.Key(InputEventKind.KeyDown, KeyCode.F4, Modifiers.Alt, '\0');
        _desktop.Key(InputEventKind.KeyDown, KeyCode.Tab, Modifiers.Alt, '\t');
        Assert.Equal([WindowEventKind.FocusLost], Events(window).Select(each => each.Kind));
        Assert.True(_lock.IsCovering);
    }

    [Theory]
    [InlineData("")]
    [InlineData("argon2id 32 3 4 00000000000000000000000000000000")]
    [InlineData("argon2id 32 3 4 00000000000000000000000000000000 ")]
    [InlineData("argon2id 32 3 4 00000000000000000000000000000000 00000000")]
    [InlineData("argon2id 1000000 3 4 00000000000000000000000000000000 0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("argon2id 32 0 4 00000000000000000000000000000000 0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("sha256 32 3 4 00000000000000000000000000000000 0000000000000000000000000000000000000000000000000000000000000000")]
    public void WhatIsNoHashMatchesNothing(string kept)
    {
        Assert.False(LockHash.Matches([], kept));
        Assert.False(LockHash.Matches("1234".ToCharArray(), kept));
    }

    [Fact]
    public void TheHashIsWithItsSaltAndFitsIntoASetting()
    {
        var one = LockHash.Make("1234".ToCharArray(), new byte[16], Cheap)!;
        var other = LockHash.Make("1234".ToCharArray(), [1, .. new byte[15]], Cheap)!;
        Assert.NotEqual(one.Split(' ')[5], other.Split(' ')[5]);
        Assert.True(LockHash.Matches("1234".ToCharArray(), one) && LockHash.Matches("1234".ToCharArray(), other));
        Assert.True(LockHash.Make("1234".ToCharArray(), new byte[16])!.Length < 256);
    }

    private void Open(string hash = "")
    {
        _lock.Set(hash, 0);
        _desktop.AsDesktop(_changed.ForSignalling(out _));
        _desktop.LockChanged();
    }

    /// <summary>#109: the machine is about to sleep, whatever the person is in the middle of.</summary>
    [Fact]
    public void BeforeASleepItIsLockedIfThereIsAPin()
    {
        Open();
        Secure();
        Assert.False(_lock.IsCovering);

        // While the first PIN is being kept: from then on there is one.
        Lock();
        Type("1234");
        Type("1234");
        Secure();
        Keep();
        Assert.Equal(LockStep.Unlock, _lock.Step);
        Type("1234");
        Assert.True(Compare());
        Assert.False(_lock.IsCovering);

        Secure();
        Assert.Equal(LockStep.Unlock, _lock.Step);

        // While the right one is being compared.
        Type("1234");
        Secure();
        Assert.True(Compare());
        Assert.Equal(LockStep.Unlock, _lock.Step);
        // A wrong one changes nothing about the next.
        Type("4321");
        Secure();
        Assert.False(Compare());
        Type("1234");
        Assert.True(Compare());
        Assert.False(_lock.IsCovering);

        // Who was choosing another has said the old one, but may be gone when it wakes.
        _desktop.ChangeLock();
        Type("1234");
        Assert.True(Compare());
        Assert.Equal(LockStep.New, _lock.Step);
        Secure();
        Assert.Equal(LockStep.Unlock, _lock.Step);

        void Secure()
        {
            _lock.Secure();
            _desktop.LockChanged();
        }
    }

    private void Lock() => _desktop.Key(InputEventKind.KeyDown, KeyCode.L, Modifiers.Gui, 'l');

    private void Wait(int seconds)
    {
        for (var i = 0; i < seconds * ScreenLock.TicksPerSecond; i++)
            _desktop.Sweep();
    }

    private bool Press(KeyCode code, char character)
    {
        var isForConsole = _desktop.Key(InputEventKind.KeyDown, code, default, character);
        _desktop.Key(InputEventKind.KeyUp, code, default, '\0');
        return isForConsole;
    }

    private void Type(string text)
    {
        foreach (var each in text)
            Press(KeyCode.Q, each);
        Press(KeyCode.Enter, '\n');
    }

    // As LockKeeper does it.
    private bool Compare()
    {
        var work = _lock.TakeWork();
        Assert.NotNull(work);
        Assert.False(work.IsNew);
        var isRight = LockHash.Matches(work.Typed, work.Hash);
        _lock.Compared(isRight);
        _desktop.LockChanged();
        return isRight;
    }

    private string? Keep()
    {
        var work = _lock.TakeWork();
        Assert.NotNull(work);
        Assert.True(work.IsNew);
        var hash = work.Typed.Length == 0 ? string.Empty : LockHash.Make(work.Typed, new byte[16], Cheap);
        _lock.Kept(hash);
        _desktop.LockChanged();
        return hash;
    }

    private ulong Window()
    {
        _desktop.OpenApp(5, "app", _changed.ForSignalling(out _));
        Assert.Equal(Status.Ok, _desktop.Open(5, "", WindowKind.Fixed, _changed.ForSignalling(out _), out var window));
        Assert.Equal(Status.Ok, _desktop.Present(5, window, PageBuffer.Allocate(1, out _), 32, 32, default, out _));
        _desktop.WindowAt(0, out var number, out _, out _, out _);
        _desktop.Activate(number);
        return window;
    }

    private List<WindowEvent> Events(ulong window)
    {
        var events = new List<WindowEvent>();
        while (_desktop.NextEvent(5, window, out var value) == Status.Ok)
            events.Add(value);
        return events;
    }

    private void Click((int X, int Y) at)
    {
        _desktop.PointerAt((at.X * 32768 + Width - 1) / Width, (at.Y * 32768 + Height - 1) / Height, default);
        _desktop.Button(0, true, default);
        _desktop.Button(0, false, default);
    }

    private (int X, int Y) Place(string word)
    {
        var lines = Text().Split('\n');
        var row = Array.FindLastIndex(lines, line => line.Contains(word, StringComparison.Ordinal));
        return ((lines[row].LastIndexOf(word, StringComparison.Ordinal) + 1) * Font.Width, row * Font.Height + 8);
    }

    // What a person reads: the letters that Display drew.
    private string Text()
    {
        _desktop.Draw();
        var text = new StringBuilder();
        for (var row = 0; row < Height / Font.Height; row++)
        {
            for (var column = 0; column < Width / Font.Width; column++)
                text.Append(Letter(column * Font.Width, row * Font.Height));
            text.Append('\n');
        }

        return text.ToString();
    }

    private static readonly uint[] s_pixels = new uint[Width * Height];

    private static char Letter(int left, int top)
    {
        for (var letter = ' '; letter <= '~'; letter++)
        {
            if (Is(letter, left, top, false) || Is(letter, left, top, true))
                return letter;
        }

        return '?';
    }

    private static bool Is(char letter, int left, int top, bool isInverse)
    {
        for (var y = 0; y < Font.Height; y++)
        {
            for (var x = 0; x < Font.Width; x++)
            {
                var isLight = (s_pixels[(top + y) * Width + left + x] >> 8 & 0xFF) > 0x80;
                if (isLight != ((Font.Rows[Font.Offset(letter) + y] >> (Font.Width - 1 - x) & 1) != 0 ^ isInverse))
                    return false;
            }
        }

        return true;
    }

    private sealed class Screen : IScreen
    {
        public int Width => CoverTests.Width;

        public int Height => CoverTests.Height;

        public void WriteRow(int x, int y, ReadOnlySpan<uint> pixels) => pixels.CopyTo(s_pixels.AsSpan(y * Width + x));
    }

    private sealed class Plain : IPixels
    {
        public void CopyRow(int x, int y, Span<uint> into) => into.Clear();
    }

    // Display makes another desktop for a screen of another size.
    private sealed class ScreenLockOn(ScreenLock screenLock)
    {
        private readonly Desktop _desktop = new(new Screen(), new Plain(), screenLock);

        public bool IsCovered => !_desktop.Key(InputEventKind.KeyDown, KeyCode.A, default, 'a');
    }
}
