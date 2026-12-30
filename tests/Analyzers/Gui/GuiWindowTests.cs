using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Gui;

/// <summary>A window with widgets (#96) at a display that the test plays: its events, the system's fonts, and a Display subsystem that was started again.</summary>
[Collection(BlockCollection.Name)]
public sealed class GuiWindowTests : IDisposable
{
    private const int Width = 160;
    private const int Height = 80;
    private readonly HostApi _app = HostApi.Start("gui-app");
    private readonly int _buffersBefore = PageBuffer.Live;

    public void Dispose()
    {
        _app.Dispose();
        Assert.Equal(_buffersBefore, PageBuffer.Live);
    }

    [Fact]
    public void AWindowNeedsAScreenAndFonts()
    {
        Assert.Equal(Status.NotFound, GuiWindow.Open("none", Width, Height, out _));
        Assert.Equal(Status.NotFound, NativeApi.Font(FontKind.Mono, out _));
        var file = FontTests.SystemFont("mono.ttf");
        _app.GrantFont(FontKind.Mono, file);
        Assert.Equal(Status.Ok, NativeApi.Font(FontKind.Mono, out var given));
        Assert.Equal(file, given);
        _app.GrantFont(FontKind.Sans, FontTests.SystemFont("sans.ttf"));
        Assert.Equal(Status.NotFound, GuiWindow.Open("none", Width, Height, out _));
        _app.GrantWindows(HostIpc.Serve(new AppDisplayDispatcher(new Screen())));
        Assert.Equal(Status.Ok, GuiWindow.Open("one", Width, Height, out var window));
        window.Close();
        Assert.Equal(Status.Ok, App.Run());

        // Larger than the screen: only one that can have another size.
        Assert.Equal(Status.Ok, GuiWindow.Open("large", 1000, 100, out window));
        Assert.Equal((640, 100), (window.Surface.Width, window.Surface.Height));
        window.Close();
        Assert.Equal(Status.InvalidArgument, GuiWindow.Open("large", 100, 900, out _, null, WindowKind.Fixed));
    }

    [Fact]
    public void WidgetsGetTheEventsAndWhatChangedIsShown()
    {
        var screen = new Screen();
        var service = HostIpc.Serve(new AppDisplayDispatcher(screen));
        _app.GrantWindows(service);
        Assert.Equal(Status.Ok, TrueTypeFont.Read(FontTests.SystemFont("sans.ttf"), out var sans));
        var font = sans.At(14);
        Assert.Equal(Status.Ok, GuiWindow.Open("one", Width, Height, out var window, Theme.Light(font, font)));
        var box = new TextBox();
        var clicks = 0;
        var button = new Button("Go", () => clicks++);
        window.Content = Stack.Down().Add(box).Add(button);
        window.Surface.Focus(box);
        _app.RunEvents();
        Assert.Equal((0, 0, Width, Height), screen.Shown);

        screen.Tell(WindowEventKind.KeyDown, character: 'a');
        screen.Tell(WindowEventKind.KeyRepeat, character: 'a');
        screen.Tell(WindowEventKind.KeyUp, character: 'a');
        _app.RunEvents();
        Assert.Equal("aa", box.Text);
        Assert.Equal((0, 0, Width, box.Bounds.Height), screen.Shown);
        var y = button.Bounds.Top + 3;
        // The right button is not the left one.
        screen.Tell(WindowEventKind.ButtonDown, 20, y, 1);
        screen.Tell(WindowEventKind.ButtonUp, 20, y, 1);
        _app.RunEvents();
        Assert.Equal(0, clicks);
        screen.Tell(WindowEventKind.ButtonDown, 20, y);
        screen.Tell(WindowEventKind.ButtonUp, 20, y);
        _app.RunEvents();
        Assert.Equal(1, clicks);

        // Another Display, which knows nothing of the window: it gets all of it.
        HostIpc.Stop(service);
        screen.Close(1);
        var next = new Screen();
        _app.GrantWindows(HostIpc.Serve(new AppDisplayDispatcher(next)));
        _app.RunEvents();
        _app.RunEvents();
        Assert.Equal((0, 0, Width, Height), next.Shown);
        window.Resize(Width + 10, Height);
        next.Tell(WindowEventKind.KeyDown, character: 'b');
        _app.RunEvents();
        Assert.Equal(((0, 0, Width + 10, Height), "aa"), (next.Shown, box.Text));

        // The person pulls at it, and wants it closed: the app may say no.
        next.Tell(WindowEventKind.ResizeWanted, Width + 30, Height + 20);
        _app.RunEvents();
        Assert.Equal((0, 0, Width + 30, Height + 20), next.Shown);
        var asked = 0;
        window.CloseRequested += request =>
        {
            asked++;
            request.Cancel();
        };
        next.Tell(WindowEventKind.CloseWanted);
        _app.RunEvents();
        Assert.Equal((1, false), (asked, window.IsClosed));
        // The button has the focus. Closed from within, it ends.
        button.Clicked = window.Close;
        next.Tell(WindowEventKind.KeyDown, character: '\n', code: KeyCode.Enter);
        next.Tell(WindowEventKind.KeyDown, character: '\n', code: KeyCode.Enter);
        _app.RunEvents();
        Assert.True(window.IsClosed);
        Assert.Equal(Status.Ok, App.Run());
        Assert.True(next.IsClosed);
    }

    internal sealed class Screen : IAppDisplay
    {
        private readonly Queue<(WindowEventKind Kind, int X, int Y, byte Button, char Character, KeyCode Code, Modifiers Modifiers)> _events = [];
        private PageBuffer? _picture;

        public (int, int, int, int) Shown { get; private set; }

        public bool IsClosed { get; private set; }

        public int Opened { get; private set; }

        public void Tell(WindowEventKind kind, int x = 0, int y = 0, byte button = 0, char character = '\0', KeyCode code = KeyCode.X,
            Modifiers modifiers = Modifiers.None) => _events.Enqueue((kind, x, y, button, character, code, modifiers));

        public Status ScreenSize(out uint width, out uint height)
        {
            (width, height) = (640, 480);
            return Status.Ok;
        }

        public Status Open(string title, WindowKind kind, Notification changed, out ulong window)
        {
            window = 1;
            Opened++;
            return Status.Ok;
        }

        public Status Close(ulong window)
        {
            IsClosed = true;
            _picture?.Close();
            return Status.Ok;
        }

        public string Title { get; private set; } = string.Empty;

        public Status SetTitle(ulong window, string title)
        {
            Title = title;
            return Status.Ok;
        }

        public Status Move(ulong window, int x, int y) => Status.Ok;

        public Status Present(ulong window, MemoryObject buffer, uint width, uint height, ReadOnlySpan<byte> areas, out MemoryObject replaced)
        {
            replaced = _picture?.Detach() ?? default;
            _picture = PageBuffer.Open(buffer, out _);
            Shown = (areas[0] | areas[1] << 8, areas[2] | areas[3] << 8, areas[4] | areas[5] << 8, areas[6] | areas[7] << 8);
            return Status.Ok;
        }

        public Status NextEvent(ulong window, out WindowEventKind kind, out KeyCode code, out Modifiers modifiers, out char character, out int x, out int y, out byte button)
        {
            var isThere = _events.TryDequeue(out var next);
            (kind, x, y, button, character, code, modifiers) = next;
            return isThere ? Status.Ok : Status.WouldBlock;
        }
    }
}
