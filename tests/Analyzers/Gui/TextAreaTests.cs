using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using Xunit;

namespace DotOS.Tests.Analyzers.Gui;

/// <summary>Text with lines (#99) by keyboard and pointer: moving, selecting, the clipboard, undoing and scrolling. Every character is 8 by 16 pixels here.</summary>
public sealed class TextAreaTests
{
    private const int Width = 200;
    private const int Height = 84;                  // five lines and the edges
    private readonly uint[] _pixels = new uint[Width * Height];
    private readonly Canvas _canvas;
    private readonly Theme _theme;
    private readonly Surface _surface;
    private readonly TextArea _area = new();
    private int _edits;

    public TextAreaTests()
    {
        // Ink in the middle of each character but for the space and what is before it, so that the caret and marks are seen between.
        byte[] file = [0x36, 0x04, 0, 16, .. Enumerable.Range(0, 256 * 16).Select(i => (byte)(i / 16 <= ' ' ? 0 : 0x1C))];
        Assert.Equal(Status.Ok, BitmapFont.Read(file, out var font));
        _theme = Theme.Light(font, font);
        _surface = new Surface(_theme, Width, Height) { Content = _area };
        _canvas = new Canvas(_pixels, Width, Height);
        _surface.Paint(_canvas);
        _surface.Focus(_area);
        _area.Edited = () => _edits++;
    }

    [Fact]
    public void LinesAreTypedJoinedAndMovedThrough()
    {
        Type("ab");
        Press(KeyCode.Enter);
        Type("cd");
        Press(KeyCode.Tab);
        Assert.Equal(("ab\ncd\t", 2, (1, 3), 6), (_area.Text, _area.LineCount, Caret, _edits));
        Press(KeyCode.Home);
        Press(KeyCode.Backspace);
        Assert.Equal(("abcd\t", (0, 2)), (_area.Text, Caret));
        Press(KeyCode.Enter);
        Press(KeyCode.Left);
        Assert.Equal((0, 2), Caret);
        Press(KeyCode.Delete);
        Assert.Equal("abcd\t", _area.Text);
        Press(KeyCode.Home, Modifiers.Control);
        Press(KeyCode.Left);
        Press(KeyCode.Backspace);
        Press(KeyCode.Up);
        Assert.Equal((0, 0), Caret);
        Press(KeyCode.End, Modifiers.Control);
        Press(KeyCode.Right);
        Press(KeyCode.Delete);
        Press(KeyCode.Down);
        Assert.Equal(("abcd\t", (0, 5), 9), (_area.Text, Caret, _edits));

        // Shortcuts are somebody else's, and what AltGr types is text.
        Assert.False(_surface.KeyDown(new KeyPress(KeyCode.S, Modifiers.Control, 's')));
        Assert.False(_surface.KeyDown(new KeyPress(KeyCode.S, Modifiers.Alt, 's')));
        Assert.True(_surface.KeyDown(new KeyPress(KeyCode.S, Modifiers.AltGr, '€')));
        Assert.Equal("abcd\t€", _area.Text);
    }

    [Fact]
    public void UpAndDownKeepTheirPlaceAlsoOverShortLinesAndTabs()
    {
        _area.Text = "abcdefgh\nab\n\tx\nabcdefgh";
        _area.Select(new TextPlace(0, 6), new TextPlace(0, 6));
        List<(int, int)> places = [];
        for (var i = 0; i < 4; i++)
        {
            Press(KeyCode.Down);
            places.Add(Caret);
        }

        // The tab is four characters wide: "x" is over the fifth.
        Assert.Equal([(1, 2), (2, 2), (3, 6), (3, 6)], places);
        Press(KeyCode.Left);
        Press(KeyCode.Up);
        Press(KeyCode.Up);
        Assert.Equal((1, 2), Caret);
        Press(KeyCode.PageDown);
        Assert.Equal((3, 5), Caret);
        Press(KeyCode.PageUp);
        Assert.Equal((0, 5), Caret);
    }

    [Fact]
    public void WordsAndPairsAreNotTornApart()
    {
        _area.Text = "one  two\n\U0001F600x";
        Press(KeyCode.Right, Modifiers.Control);
        Assert.Equal((0, 5), Caret);
        Press(KeyCode.Right, Modifiers.Control);
        Press(KeyCode.Right, Modifiers.Control);
        Assert.Equal((1, 0), Caret);
        Press(KeyCode.Right);
        Assert.Equal((1, 2), Caret);
        Press(KeyCode.Backspace);
        Assert.Equal("one  two\nx", _area.Text);
        Press(KeyCode.Backspace, Modifiers.Control);
        Press(KeyCode.Backspace, Modifiers.Control);
        Assert.Equal("one  x", _area.Text);
        Press(KeyCode.Home);
        Press(KeyCode.Delete, Modifiers.Control);
        Assert.Equal("x", _area.Text);
    }

    [Fact]
    public void WhatIsSelectedIsCopiedCutAndPasted()
    {
        _area.Text = "one\ntwo\nthree";
        Press(KeyCode.Right);
        Press(KeyCode.Down, Modifiers.Shift);
        Press(KeyCode.Down, Modifiers.Shift);
        Assert.Equal("ne\ntwo\nt", _area.Selected);
        Press(KeyCode.C, Modifiers.Control);
        Press(KeyCode.Right);
        Assert.Equal((2, 1), Caret);
        Press(KeyCode.C, Modifiers.Control);        // of nothing, which leaves what is there
        Press(KeyCode.V, Modifiers.Control);
        Assert.Equal("one\ntwo\ntne\ntwo\nthree", _area.Text);
        Press(KeyCode.A, Modifiers.Control);
        Press(KeyCode.X, Modifiers.Control);
        Assert.Equal((string.Empty, 1, false), (_area.Text, _area.LineCount, _area.HasSelection));
        Press(KeyCode.V, Modifiers.Control);
        Assert.Equal("one\ntwo\ntne\ntwo\nthree", _surface.Clipboard);

        // In a line of a dialog the lines become one.
        var box = new TextBox();
        _surface.Open(box);
        _surface.Focus(box);
        Press(KeyCode.V, Modifiers.Control);
        Assert.Equal("one two tne two three", box.Text);
        box.Select(0, 4);
        Press(KeyCode.X, Modifiers.Control);
        Assert.Equal(("two tne two three", "one "), (box.Text, _surface.Clipboard));
    }

    [Fact]
    public void WhatIsTypedIsUndoneByWordAndComesBack()
    {
        Type("one two");
        Press(KeyCode.Enter);
        Type("ab");
        Press(KeyCode.Backspace);
        Press(KeyCode.Backspace);
        List<string> seen = [];
        while (_area.CanUndo)
        {
            Press(KeyCode.Z, Modifiers.Control);
            seen.Add(_area.Text);
        }

        Assert.Equal(["one two\nab", "one two\n", "one two", "one ", ""], seen);
        Press(KeyCode.Z, Modifiers.Control);
        for (var i = 0; i < 6; i++)
            Press(KeyCode.Y, Modifiers.Control);
        Assert.Equal(("one two\n", false), (_area.Text, _area.CanRedo));

        // Typing somewhere else begins anew, and drops what was undone.
        Press(KeyCode.Z, Modifiers.Control);
        Press(KeyCode.Home, Modifiers.Control);
        Type("x");
        Assert.False(_area.CanRedo);
        Press(KeyCode.Right);
        Type("y");
        Press(KeyCode.Z, Modifiers.Control);
        Assert.StartsWith("xone", _area.Text);
        _area.Text = "new";
        Assert.False(_area.CanUndo);
    }

    /// <summary>Random edits against a plain string: the lines, the length limit and undoing all of it.</summary>
    [Fact]
    public void EditsGiveWhatAStringGives()
    {
        var random = new Random(99);
        var text = string.Empty;
        _area.MaxLength = 200;
        List<string> before = [];
        for (var i = 0; i < 900; i++)
        {
            int from = random.Next(text.Length + 1), to = random.Next(text.Length + 1);
            _area.Select(Place(text, from), Place(text, to));
            (from, to) = (Math.Min(from, to), Math.Max(from, to));
            Assert.Equal(text[from..to], _area.Selected);
            var with = string.Concat(Enumerable.Range(0, random.Next(8)).Select(_ => "ab \n"[random.Next(4)]));
            _surface.Clipboard = with;
            Press(KeyCode.V, Modifiers.Control);
            var next = text[..from] + with + text[to..];
            if (next.Length > 200 || (from == to && with.Length == 0))
                continue;
            before.Add(text);
            text = next;
            Assert.Equal(text, _area.Text);
            Assert.Equal(text.Count(c => c == '\n') + 1, _area.LineCount);
            Assert.Equal((Place(text, from + with.Length).Line, Place(text, from + with.Length).Column), Caret);
        }

        for (var i = before.Count - 1; i >= 0; i--)
        {
            _area.Undo();
            Assert.Equal(before[i], _area.Text);
        }

        Assert.True(before.Count > 400);
        Assert.False(_area.CanUndo);

        static TextPlace Place(string text, int at)
        {
            var line = text[..at].Count(c => c == '\n');
            return new TextPlace(line, at - (text[..at].LastIndexOf('\n') + 1));
        }
    }

    [Fact]
    public void TheCaretStaysInSightAndThePointerFindsIt()
    {
        _area.Text = string.Join('\n', Enumerable.Range(0, 20).Select(i => $"{i:00}" + new string('x', 48)));
        Assert.Equal((8, 2), CaretOnScreen());
        for (var i = 0; i < 6; i++)
            Press(KeyCode.Down);
        // The seventh line is the last of five in sight.
        Assert.Equal((8, 66), CaretOnScreen());
        Press(KeyCode.End);
        Assert.Equal((8 + Width - 16 - 12 - 2, 66), CaretOnScreen());
        Press(KeyCode.Home);
        Assert.Equal((8, 66), CaretOnScreen());

        _surface.PointerDown(8 + 17, 2 + 16);
        Assert.Equal((3, 2), Caret);
        _surface.PointerMove(8 + 32, 2);
        Assert.Equal(((2, 4), 46 + 1 + 2), (Caret, _area.Selected.Length));
        // Pulled beyond the edge it goes on, a line each time.
        _surface.PointerMove(8, 1000);
        Assert.Equal((7, 0), Caret);
        _surface.PointerMove(8, 1001);
        Assert.Equal((8, 0), Caret);
        _surface.PointerUp(8, 1001);
        _surface.PointerMove(8, 2);
        Assert.Equal((8, 0), Caret);
        _surface.PointerDown(8 + 80, 2 + 16, Modifiers.Shift);
        Assert.Equal((5, 10), Caret);
        _surface.PointerUp(0, 0);

        // The wheel moves only what is seen.
        _surface.Wheel(5);
        _surface.Paint(_canvas);
        Assert.Equal((5, 10), Caret);
        _surface.PointerDown(8, 2);
        Assert.Equal((15, 0), Caret);
    }

    [Fact]
    public void WhatIsSelectedIsMarkedWithTheEndsOfItsLines()
    {
        _area.Text = "ab\n\tb\nc";
        _area.Select(new TextPlace(0, 1), new TextPlace(2, 0));
        _surface.Paint(_canvas);
        Assert.Equal(["1,2", "0,1,2,3,4,5", ""], Enumerable.Range(0, 3).Select(Marked));
        _surface.Focus(null);
        _surface.Paint(_canvas);
        Assert.Equal(string.Empty, Marked(1));

        string Marked(int line) => string.Join(',', Enumerable.Range(0, 8).Where(i => At(8 + (i * 8) + 1, 2 + (line * 16)) == _theme.Accent));
    }

    [Fact]
    public void AQuestionTakesOneAnswer()
    {
        List<int> answers = [];
        Question.Ask(_surface, "Save it?", answers.Add, "Yes", "No", "Cancel");
        Press(KeyCode.X, Modifiers.None, 'x');
        Assert.Equal(string.Empty, _area.Text);
        Press(KeyCode.Enter);
        Assert.Equal([0], answers);
        Assert.False(_surface.HasOverlay);
        Type("x");
        Assert.Equal("x", _area.Text);
        Question.Ask(_surface, "Save it?", answers.Add, "Yes", "No", "Cancel");
        Press(KeyCode.Tab);
        Press(KeyCode.Space);
        Question.Ask(_surface, "Save it?", answers.Add, "Yes", "No", "Cancel");
        Press(KeyCode.Escape);
        Assert.Equal([0, 1, Question.None], answers);
    }

    private (int, int) Caret => (_area.Caret.Line, _area.Caret.Column);

    private void Type(string text)
    {
        foreach (var letter in text)
            Press(KeyCode.K, Modifiers.None, letter);
    }

    private void Press(KeyCode code, Modifiers modifiers = Modifiers.None, char character = '\0') => _surface.KeyDown(new KeyPress(code, modifiers, character));

    // One pixel wide, which no letter is.
    private (int, int) CaretOnScreen()
    {
        _surface.Paint(_canvas);
        return (from y in Enumerable.Range(0, 5).Select(line => 2 + (line * 16))
                from x in Enumerable.Range(8, Width - 16 - 12 - 1)     // the last column can have a part of a letter
                where At(x, y) == _theme.Foreground && At(x - 1, y) != _theme.Foreground && At(x + 1, y) != _theme.Foreground
                select (x, y)).ToArray() is [var one] ? one : throw new InvalidOperationException("no caret, or more than one");
    }

    private uint At(int x, int y) => _pixels[(y * Width) + x] | 0xFF000000;
}
