using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Gui;

/// <summary>Widgets (#96) by keyboard and by pointer, layouts, and that only what changed is painted. Every character is 8 by 16 pixels here.</summary>
public sealed class WidgetTests
{
    private const int Width = 400;
    private const int Height = 300;
    private readonly uint[] _pixels = new uint[Width * Height];
    private readonly Canvas _canvas;
    private readonly Theme _theme;
    private readonly Surface _surface;
    private readonly List<string> _heard = [];

    public WidgetTests()
    {
        byte[] file = [0x36, 0x04, 0, 16, .. Enumerable.Repeat((byte)0xFF, 256 * 16)];
        Assert.Equal(Status.Ok, BitmapFont.Read(file, out var font));
        _theme = Theme.Light(font, font);
        _surface = new Surface(_theme, Width, Height);
        _canvas = new Canvas(_pixels, Width, Height);
    }

    [Fact]
    public void AStackSharesWhatIsLeft()
    {
        Button one = new("ab"), two = new("abc"), three = new("a"), hidden = new("abcdefgh") { IsVisible = false };
        var stack = Stack.Down().Add(one).Add(hidden).Add(two, fills: true).Add(three, fills: true);
        stack.Padding = 10;
        _surface.Content = stack;
        Paint();
        // A button is 24 high; two gaps of 8.
        Assert.True(one.Bounds.Is(new Rect(10, 10, 380, 24)) && two.Bounds.Is(new Rect(10, 42, 380, 120)) && three.Bounds.Is(new Rect(10, 170, 380, 120)));
        hidden.IsVisible = true;
        Paint();
        Assert.True(two.Bounds.Is(new Rect(10, 74, 380, 104)), "when another one is shown");
        stack.Remove(hidden);
        Paint();
        Assert.True(two.Bounds.Is(new Rect(10, 42, 380, 120)) && hidden.Surface == null);
        Assert.Equal((76, 108), (stack.Measure(Width).Width, stack.Measure(Width).Height));

        _surface.Content = Stack.Across().Add(new Label("abc")).Add(new Label("a"), fills: true).Add(new Label("ab"));
        Paint();
        var across = _surface.Content;
        Assert.Equal([(0, 24), (32, 344), (384, 16)], Enumerable.Range(0, 3).Select(i => (across.ChildAt(i).Bounds.Left, across.ChildAt(i).Bounds.Width)));
        Assert.Throws<Exception>(() => Stack.Down().Add(across.ChildAt(0)));
    }

    [Fact]
    public void AGridHasColumnsThatFit()
    {
        var grid = new Grid(false, true).Add(new Label("Name")).Add(new TextBox()).Add(new Label("Number")).Add(new TextBox()).Add(new Label("a\nb\nc"));
        _surface.Content = grid;
        Paint();
        Assert.Equal([(0, 0, 48, 24), (56, 0, 344, 24), (0, 32, 48, 24), (56, 32, 344, 24), (0, 64, 48, 48)], Children(grid));
        Assert.Equal(112, grid.Measure(Width).Height);
    }

    [Fact]
    public void ALabelIsCutOrGoesOnBelow()
    {
        var label = new Label("one two three") { Wraps = true };
        Assert.Null(label.Surface);
        _surface.Content = Stack.Down().Add(label);
        Paint();
        Assert.Equal((104, 16), (label.Measure(200).Width, label.Measure(200).Height));
        // A word that is too long by itself is not broken.
        Assert.Equal((56, 32), (label.Measure(60).Width, label.Measure(60).Height));
        Assert.Equal(48, label.Measure(20).Height);
        label.Wraps = false;
        // Three characters and the ellipsis in 39 pixels.
        Array.Clear(_pixels);
        Label.PaintCut(_canvas, _theme.Text, "abcdefgh", new Rect(0, 0, 39, 16), 0xFF123456);
        Assert.Equal(32, _pixels.Take(Width).Count(pixel => pixel == 0x123456));
    }

    [Fact]
    public void AButtonIsPressedByKeyAndByPointer()
    {
        Button one = new("one", () => _heard.Add("one")), two = new("two", () => _heard.Add("two")), off = new("off", () => _heard.Add("off")) { IsEnabled = false };
        _surface.Content = Stack.Down().Add(one).Add(off).Add(two);
        Press(KeyCode.Enter);
        Assert.Empty(_heard);
        Press(KeyCode.Tab);
        Assert.True(one.HasFocus);
        Press(KeyCode.Tab);
        Assert.True(two.HasFocus, "the one that is off is left out");
        Press(KeyCode.Space);
        Press(KeyCode.Tab);
        Press(KeyCode.Enter);
        Press(KeyCode.Tab, Modifiers.Shift);
        Press(KeyCode.Enter);
        Assert.Equal(["two", "one", "two"], Heard());

        Click(one);
        Assert.True(one.HasFocus);
        Click(off);
        // Let go beside it, and beside and back.
        _surface.PointerDown(5, 5);
        _surface.PointerMove(5, 200);
        _surface.PointerUp(5, 200);
        Assert.Equal(["one"], Heard());
        _surface.PointerDown(5, 5);
        _surface.PointerMove(5, 200);
        _surface.PointerMove(6, 6);
        _surface.PointerUp(6, 6);
        Assert.Equal(["one"], Heard());
        two.IsVisible = false;
        Press(KeyCode.Tab);
        Assert.True(one.HasFocus);
        // One that goes takes the focus and the pointer along.
        _surface.PointerDown(5, 5);
        ((Stack)_surface.Content).Remove(one);
        _surface.PointerUp(5, 5);
        Assert.True(Heard().Length == 0 && _surface.Focused == null);
    }

    [Fact]
    public void TextIsTypedSelectedAndTakenAway()
    {
        var box = new TextBox { MaxLength = 20 };
        box.Edited = () => _heard.Add(box.Text);
        box.Submitted = () => _heard.Add("!" + box.Text);
        _surface.Content = Stack.Down().Add(box);
        _surface.Focus(box);
        Type("ab c");
        Press(KeyCode.Left);
        Press(KeyCode.Backspace);
        Type("-");
        Assert.Equal(["a", "ab", "ab ", "ab c", "abc", "ab-c"], Heard());
        Press(KeyCode.Enter);
        Assert.Equal(["!ab-c"], Heard());
        Press(KeyCode.Home);
        Press(KeyCode.Delete);
        Press(KeyCode.Right, Modifiers.Shift);
        Press(KeyCode.Right, Modifiers.Shift);
        Assert.Equal("b-", box.Selected);
        Type("X");
        Assert.Equal(("Xc", 1), (box.Text, box.Caret));

        box.Text = "one two  three";
        Press(KeyCode.Left, Modifiers.Control);
        Assert.Equal(9, box.Caret);
        Press(KeyCode.Backspace, Modifiers.Control);
        Assert.Equal("one three", box.Text);
        Press(KeyCode.Home);
        Press(KeyCode.Right, Modifiers.Control);
        Assert.Equal(4, box.Caret);
        Press(KeyCode.End, Modifiers.Shift);
        Press(KeyCode.Left);
        Assert.Equal((4, ""), (box.Caret, box.Selected));
        Press(KeyCode.A, Modifiers.Control);
        Press(KeyCode.Backspace);
        Assert.Equal("", box.Text);
        Press(KeyCode.Backspace);
        Press(KeyCode.Delete);

        // Shortcuts type nothing, AltGr does; one character of two chars stays whole.
        _surface.KeyDown(new KeyPress(KeyCode.S, Modifiers.Control, 's'));
        _surface.KeyDown(new KeyPress(KeyCode.E, Modifiers.AltGr, 'é'));
        Assert.Equal("é", box.Text);
        box.Text = "a😀b";
        Press(KeyCode.Left);
        Press(KeyCode.Left);
        Assert.Equal(1, box.Caret);
        Press(KeyCode.Delete);
        Assert.Equal("ab", box.Text);
        box.Text = new string('x', 20);
        Type("y");
        Assert.Equal(20, box.Text.Length);

        // By pointer: 8 pixels of space, then 8 to a character.
        box.Text = "abcdef";
        _surface.PointerDown(8 + 17, 10);
        _surface.PointerMove(8 + 41, 10);
        _surface.PointerUp(8 + 41, 10);
        Assert.Equal("cde", box.Selected);
        _surface.PointerMove(8, 10);
        Assert.Equal("cde", box.Selected);
        _surface.PointerDown(8, 10, Modifiers.Shift);
        Assert.Equal("ab", box.Selected);
    }

    [Fact]
    public void LongTextScrollsWithTheCaret()
    {
        var box = new TextBox(4);
        _surface.Content = Stack.Across().Add(box);
        _surface.Focus(box);
        Type("abcdefgh");
        Paint();
        // The caret, one pixel, at the right edge.
        Assert.Equal(_theme.Foreground & 0xFFFFFF, _pixels[(150 * Width) + 8 + 32 - 2]);
        Press(KeyCode.Home);
        Paint();
        Assert.Equal(_theme.Foreground & 0xFFFFFF, _pixels[(150 * Width) + 8]);
        _surface.PointerDown(8 + 9, 140);
        Assert.Equal(1, box.Caret);
    }

    [Fact]
    public void AListIsChosenFrom()
    {
        var list = new ListBox(3);
        list.SelectionChanged = () => _heard.Add(list.Selected);
        list.Activated = () => _heard.Add("!" + list.Selected);
        list.Set(Enumerable.Range(0, 20).Select(i => "item " + i));
        // Rows of 20, and an edge.
        _surface.Content = Stack.Down().Add(list);
        Paint();
        Assert.Equal(62, list.Bounds.Height);
        Press(KeyCode.Tab);
        Press(KeyCode.Down);
        Press(KeyCode.Down);
        Press(KeyCode.Enter);
        Press(KeyCode.PageDown);
        Press(KeyCode.Up);
        Press(KeyCode.End);
        Press(KeyCode.Down);
        Press(KeyCode.Home);
        Press(KeyCode.Up);
        Assert.Equal(["item 0", "item 1", "!item 1", "item 3", "item 2", "item 19", "item 0"], Heard());

        Click(10, 45);
        Click(10, 25);
        Click(10, 25);
        Assert.Equal(["item 2", "item 1", "!item 1"], Heard());
        _surface.PointerMove(10, 25);
        _surface.Wheel(1);
        // Three rows on.
        Click(10, 5);
        Assert.Equal(["item 3"], Heard());
        // Below the thumb: a page of 60 pixels.
        Click(Width - 5, 58);
        Click(10, 5);
        Assert.Equal(["item 6"], Heard());
        list.SelectedIndex = 19;
        Click(10, 45);
        Assert.Empty(Heard());
        list.Set(["only"]);
        Assert.Null(list.Selected);
        Click(10, 30);
        Click(10, 5);
        Assert.Equal(["only"], Heard());
    }

    [Fact]
    public void WhatGetsTheFocusScrollsIntoSight()
    {
        var buttons = Enumerable.Range(0, 20).Select(i => new Button("b" + i, () => _heard.Add("b" + i))).ToList();
        var stack = Stack.Down();
        buttons.ForEach(button => stack.Add(button));
        var view = new ScrollView(stack);
        _surface.Content = view;
        Paint();
        for (var i = 0; i < 12; i++)
            Press(KeyCode.Tab);
        // The twelfth ends at 12 * 32 - 8.
        Assert.Equal(376 - Height, view.Position);
        Click(20, Height - 10);
        Assert.Equal(["b11"], Heard());
        Press(KeyCode.PageDown);
        Assert.Equal(632 - Height, view.Position);
        Press(KeyCode.Tab, Modifiers.Shift);
        Assert.Equal(10 * 32, view.Position);
        // The thumb is dragged to the top and further.
        _surface.PointerDown(Width - 5, 200);
        _surface.PointerMove(Width - 5, 100);
        Assert.InRange(view.Position, 1, 319);
        _surface.PointerMove(Width - 5, -500);
        _surface.PointerUp(Width - 5, -500);
        Assert.Equal(0, view.Position);
        _surface.PointerMove(Width - 5, 200);
        Assert.Equal(0, view.Position);
        // Little content needs no scrolling.
        _surface.Content = view = new ScrollView(Stack.Down().Add(new Button("a")));
        Press(KeyCode.PageDown);
        Assert.Equal(0, view.Position);
    }

    [Fact]
    public void MenusAreUsedByKeyAndByPointer()
    {
        var box = new TextBox();
        var bar = new MenuBar(
            new Menu("File", new MenuItem("Open", () => _heard.Add("open"), KeyCode.O), new MenuItem("Save", () => _heard.Add("save"), KeyCode.S) { IsEnabled = false }, new MenuItem("Quit", () => _heard.Add("quit"))),
            new Menu("Edit", new MenuItem("All", () => _heard.Add("all"))));
        _surface.Content = Stack.Down().Add(bar).Add(box);
        _surface.Focus(box);
        Press(KeyCode.O, Modifiers.Control);
        Press(KeyCode.S, Modifiers.Control);
        Press(KeyCode.O);
        Assert.Equal(["open"], Heard());

        Press(KeyCode.F10);
        Assert.True(_surface.HasOverlay && !box.HasFocus);
        Press(KeyCode.O, Modifiers.Control);
        Type("x");
        Press(KeyCode.Down);
        Press(KeyCode.Enter);
        Assert.True(!_surface.HasOverlay && box.HasFocus && box.Text.Length == 0);
        Assert.Equal(["quit"], Heard());
        Press(KeyCode.F10);
        Press(KeyCode.Left);
        Press(KeyCode.Enter);
        Press(KeyCode.F10);
        Press(KeyCode.Escape);
        Assert.Equal(["all"], Heard());

        // Titles of 48 pixels, rows of 24 under a bar of 24.
        Click(10, 10);
        _surface.PointerMove(10, 60);
        Click(10, 60);
        Assert.True(_surface.HasOverlay, "one that is off does nothing");
        Click(60, 10);
        Click(60, 30);
        Assert.Equal(["all"], Heard());
        Click(10, 10);
        Click(300, 200);
        Assert.True(!_surface.HasOverlay && Heard().Length == 0);
        Click(10, 10);
        Click(10, 10);
        Assert.False(_surface.HasOverlay);
    }

    [Fact]
    public void OnlyWhatChangedIsPainted()
    {
        Label one = new("one"), two = new("two");
        var button = new Button("button");
        _surface.Content = Stack.Down().Add(one).Add(two).Add(button);
        Assert.True(Paint().Is(new Rect(0, 0, Width, Height)));
        Assert.True(Paint().IsEmpty);
        two.Text = "owt";
        Assert.True(Paint().Is(new Rect(0, 24, Width, 16)));
        two.Text = "owt";
        Assert.True(Paint().IsEmpty);
        _surface.Focus(button);
        Assert.True(Paint().Is(button.Bounds));
        // What is hidden or nowhere paints nothing; what moves paints both places.
        one.IsVisible = false;
        Paint();
        one.Text = "other";
        Assert.True(Paint().IsEmpty);

        // Painted in parts it is the same picture as painted whole.
        Press(KeyCode.Tab);
        two.Text = "two";
        Paint();
        var parts = _pixels.ToArray();
        _surface.Theme = _theme;
        Assert.True(Paint().Is(new Rect(0, 0, Width, Height)));
        Assert.Equal(_pixels, parts);
        _surface.Theme = Theme.Dark(_theme.Text, _theme.Code);
        Paint();
        Assert.Equal(_surface.Theme.Background & 0xFFFFFF, _pixels[^1]);
    }

    [Fact]
    public void PaintingAgainAllocatesNothing()
    {
        var list = new ListBox();
        list.Set(Enumerable.Range(0, 100).Select(i => "a line that is longer than there is room for, number " + i));
        var box = new TextBox { Text = "some text" };
        var bar = new MenuBar(new Menu("File", new MenuItem("Open", null!, KeyCode.O)));
        _surface.Content = Stack.Down().Add(bar).Add(new Label("one\ntwo") { Wraps = true }).Add(new ScrollView(new Button("go"))).Add(box).Add(list, fills: true);
        _surface.Focus(box);
        box.Select(0, 4);
        Press(KeyCode.F10);
        for (var i = 0; i < 3; i++)
            PaintAll();
        var before = GC.GetAllocatedBytesForCurrentThread();
        PaintAll();
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());

        void PaintAll()
        {
            _surface.Damage(new Rect(0, 0, Width, Height));
            _surface.Paint(_canvas);
        }
    }

    [Fact]
    public void AFileIsChosenInTheDirectoryOnly()
    {
        var root = new OpenedDirectory(HostIpc.Serve(new FileSystemDispatcher(new Files("", ["b.txt", "a.txt", "notes/c.txt", "notes/old/d.txt"]))));
        var box = new TextBox();
        _surface.Content = Stack.Down().Add(box);
        _surface.Focus(box);

        FileDialog.Open(_surface, root, _heard.Add);
        Assert.Equal(["notes/", "a.txt", "b.txt"], Listed());
        Press(KeyCode.Down);
        Press(KeyCode.Down);
        Press(KeyCode.Enter);
        Assert.Equal(["a.txt"], Heard());
        Assert.True(box.HasFocus && !_surface.HasOverlay);

        FileDialog.Open(_surface, root, _heard.Add);
        Press(KeyCode.Down);
        Press(KeyCode.Enter);
        Assert.Equal(["../", "old/", "c.txt"], Listed().Select(line => line == ".." ? "../" : line));
        Press(KeyCode.Down);
        Press(KeyCode.Down);
        Press(KeyCode.Enter);
        Press(KeyCode.Down);
        Press(KeyCode.Enter);
        Press(KeyCode.End);
        Press(KeyCode.Tab);
        Assert.Equal("c.txt", ((TextBox)_surface.Focused).Text);
        Press(KeyCode.Enter);
        Assert.Equal(["notes/c.txt"], Heard());

        // What is typed does not lead out of it.
        FileDialog.Open(_surface, root, _heard.Add);
        Press(KeyCode.Tab);
        foreach (var name in new[] { "../b.txt", "..", "notes/c.txt", "none.txt", " " })
        {
            ((TextBox)_surface.Focused).Text = name;
            Press(KeyCode.Enter);
            Assert.True(_surface.HasOverlay && Heard().Length == 0, name);
        }

        Press(KeyCode.Escape);
        Assert.True(!_surface.HasOverlay && Heard().Length == 0);

        // Saving asks before it replaces something, and again after the name was changed.
        FileDialog.Save(_surface, root, "new.txt", _heard.Add);
        Press(KeyCode.Enter);
        Assert.Equal(["new.txt"], Heard());
        FileDialog.Save(_surface, root, "a.txt", _heard.Add);
        Press(KeyCode.Enter);
        Type("b.txt");
        Press(KeyCode.Enter);
        Type("");
        Assert.Empty(Heard());
        Press(KeyCode.Enter);
        Assert.Equal(["b.txt"], Heard());

        // A folder (#186): the one that is shown, whatever is chosen in the list, and without files.
        FileDialog.Ask(_surface, root, "Which?", "notes", string.Empty, FileChoice.Folder, _heard.Add, () => _heard.Add("none"), "Again");
        Assert.Equal(["..", "old/"], Listed());
        Press(KeyCode.Down);
        Press(KeyCode.Down);
        Press(KeyCode.Enter);
        Assert.Equal([".."], Listed());
        Press(KeyCode.Tab);
        Press(KeyCode.Tab);
        Press(KeyCode.Enter);
        Assert.Equal(["notes/old"], Heard());
        FileDialog.Ask(_surface, root, "Which?", string.Empty, string.Empty, FileChoice.Folder, _heard.Add, () => _heard.Add("none"));
        Press(KeyCode.Escape);
        Assert.Equal(["none"], Heard());
        root.Close();
    }

    private string[] Listed()
    {
        var list = Assert.IsType<ListBox>(_surface.Focused);
        return [.. Enumerable.Range(0, list.Count).Select(i => list[i])];
    }

    private Rect Paint() => _surface.Paint(_canvas);

    private string[] Heard()
    {
        string[] heard = [.. _heard];
        _heard.Clear();
        return heard;
    }

    private void Press(KeyCode code, Modifiers modifiers = Modifiers.None) =>
        _surface.KeyDown(new KeyPress(code, modifiers, code == KeyCode.Enter ? '\n' : code == KeyCode.Tab ? '\t' : code == KeyCode.Space ? ' ' : '\0'));

    private void Type(string text)
    {
        foreach (var character in text)
            _surface.KeyDown(new KeyPress(KeyCode.X, Modifiers.None, character));
    }

    private void Click(int x, int y)
    {
        _surface.PointerDown(x, y);
        _surface.PointerUp(x, y);
    }

    // Only for what lies directly in the content.
    private void Click(Widget widget) => Click(widget.Bounds.Left + 5, widget.Bounds.Top + 5);

    private static IEnumerable<(int, int, int, int)> Children(Widget widget) =>
        Enumerable.Range(0, widget.ChildCount).Select(i => widget.ChildAt(i).Bounds).Select(area => (area.Left, area.Top, area.Width, area.Height));

    // A directory of files that nobody reads.
    private sealed class Files(string directory, string[] paths) : IFileSystem
    {
        public Status Open(string path, FileRights rights, FileCreation creation, out Endpoint session, out bool isDirectory)
        {
            isDirectory = paths.Any(each => each.StartsWith(Full(path) + "/", StringComparison.Ordinal));
            session = isDirectory ? HostIpc.Serve(new FileSystemDispatcher(new Files(Full(path) + "/", paths))) : default;
            return isDirectory ? Status.Ok : Status.NotFound;
        }

        public Status Stat(string path, out bool isDirectory, out ulong length, out ulong created, out ulong modified)
        {
            (length, created, modified) = (0, 0, 0);
            isDirectory = paths.Any(each => each.StartsWith(Full(path) + "/", StringComparison.Ordinal));
            return isDirectory || paths.Contains(Full(path)) ? Status.Ok : Status.NotFound;
        }

        public Status ReadDirectory(ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified)
        {
            var names = paths.Where(each => each.StartsWith(directory, StringComparison.Ordinal)).Select(each => each[directory.Length..])
                .Select(each => each.Contains('/') ? each[..(each.IndexOf('/') + 1)] : each).Distinct().ToList();
            (next, length, modified) = (position + 1, 0, 0);
            var isThere = position < (ulong)names.Count;
            name = isThere ? names[(int)position].TrimEnd('/') : string.Empty;
            isDirectory = isThere && names[(int)position].EndsWith('/');
            return isThere ? Status.Ok : Status.NotFound;
        }

        public Status Close() => Status.Ok;

        public Status OpenNames(string first, FileRights firstRights, string second, FileRights secondRights, out Endpoint session) => throw new NotSupportedException();

        public Status NamedPath(string name, out string path) => throw new NotSupportedException();

        public Status MakeDirectory(string path) => Status.MissingRights;

        public Status Remove(string path) => Status.MissingRights;

        public Status Rename(string path, string newPath) => Status.MissingRights;

        public Status Exchange(string path, string otherPath) => Status.MissingRights;

        public Status Read(ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read) => throw new NotSupportedException();

        public Status Write(ulong offset, uint count, MemoryObject buffer, out MemoryObject returned, out ulong writtenAt) => throw new NotSupportedException();

        public Status SetLength(ulong length) => Status.MissingRights;

        public Status Flush() => Status.Ok;

        public Status NextVolume(ulong after, out ulong number, out string path, out string format, out string label, out ulong totalBytes, out ulong freeBytes, out bool isReadOnly) => throw new NotSupportedException();

        public Status MaxBytes(out uint bytes) => throw new NotSupportedException();

        private string Full(string path) => directory + path;
    }
}
