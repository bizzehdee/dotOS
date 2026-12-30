using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Samples.CountApp;
using DotOS.Samples.GuessApp;
using DotOS.Samples.StopwatchApp;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.Gui;
using Xunit;

namespace DotOS.Tests.Analyzers.Samples;

/// <summary>What the example apps (#212) do, apart from where they do it.</summary>
[Collection(BlockCollection.Name)]
public sealed class SampleAppTests : IDisposable
{
    private const ulong Second = 1_000_000_000;

    private readonly HostApi _app = HostApi.Start("sample");
    private readonly GuiWindowTests.Screen _screen = new();
    private ulong _now = 5 * Second;

    public void Dispose() => _app.Dispose();

    [Fact]
    public void TheGameSaysWhereTheNumberIs()
    {
        var game = new Game(42);
        Assert.Equal("A number from 1 to 100, please.", game.Answer("many"));
        Assert.Equal("A number from 1 to 100, please.", game.Answer("0"));
        Assert.Equal("A number from 1 to 100, please.", game.Answer("101"));
        Assert.Equal("Higher.", game.Answer("41"));
        Assert.Equal("Lower.", game.Answer(" 43 "));
        Assert.False(game.IsOver);
        Assert.Equal("Right! That took you 3 guesses.", game.Answer("42"));
        Assert.True(game.IsOver);
        Assert.Equal("Right, the first time!", new Game(1).Answer("1"));
    }

    [Theory]
    [InlineData("", "0 lines, 0 words, 0 characters")]
    [InlineData("a", "1 line, 1 word, 1 character")]
    [InlineData(" two  words ", "1 line, 2 words, 12 characters")]
    [InlineData("one\ntwo\n", "3 lines, 2 words, 8 characters")]
    public void TextIsCounted(string text, string expected) => Assert.Equal(expected, TextCount.Describe(text));

    [Fact]
    public void TheCountFollowsWhatIsTyped()
    {
        var window = Open();
        var count = new CountWindow(window);
        foreach (var letter in "hi you")
            _screen.Tell(WindowEventKind.KeyDown, character: letter);
        _screen.Tell(WindowEventKind.KeyDown, code: KeyCode.Enter);
        _app.RunEvents();
        Assert.Equal("2 lines, 2 words, 7 characters", count.Count);
        window.Close();
    }

    [Theory]
    [InlineData(0, "0:00.0")]
    [InlineData(62_390, "1:02.3")]
    [InlineData(6_000_000, "100:00.0")]
    public void ATimeIsWrittenOut(ulong milliseconds, string expected) => Assert.Equal(expected, Stopwatch.Text(milliseconds * 1_000_000));

    [Fact]
    public void TheWatchRunsStopsAndGoesOn()
    {
        var window = Open();
        var watch = new StopwatchWindow(window, () => _now);
        // Start, Lap and Reset, each reached with Tab.
        Press(KeyCode.Space);
        Pass(Second * 3 / 2);
        Assert.Equal("0:01.5", watch.Time);
        Press(KeyCode.Tab, KeyCode.Space);
        Press(KeyCode.Tab, KeyCode.Tab, KeyCode.Tab, KeyCode.Space);
        Pass(Second);
        Assert.Equal(("0:01.5", 1), (watch.Time, watch.Laps));

        Press(KeyCode.Space);
        Pass(Second);
        Assert.Equal("0:02.5", watch.Time);
        Press(KeyCode.Tab, KeyCode.Tab, KeyCode.Space);
        Assert.Equal(("0:00.0", 0), (watch.Time, watch.Laps));
        Pass(Second);
        Assert.Equal("0:01.0", watch.Time);
        window.Close();
    }

    private GuiWindow Open()
    {
        _app.GrantScreen(HostIpc.Serve(new AppDisplayDispatcher(_screen)));
        Assert.Equal(Status.Ok, TrueTypeFont.Read(FontTests.SystemFont("sans.ttf"), out var sans));
        Assert.Equal(Status.Ok, GuiWindow.Open("sample", 400, 300, out var window, Theme.Light(sans.At(14), sans.At(14))));
        return window;
    }

    private void Pass(ulong nanoseconds)
    {
        _now += nanoseconds;
        _app.Advance(nanoseconds);
        _app.RunEvents();
    }

    private void Press(params KeyCode[] codes)
    {
        foreach (var code in codes)
            _screen.Tell(WindowEventKind.KeyDown, code: code);
        _app.RunEvents();
    }
}
