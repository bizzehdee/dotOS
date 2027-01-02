using System.Buffers.Binary;
using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary><c>dk symbolize</c> (#206) on reports as Log writes them, damaged ones, and programs' files. <c>CrashReportTests</c> has real ones.</summary>
public class CrashReportsTests
{
    private const string Build = "0123456789abcdef";
    private const string Other = "fedcba9876543210";

    [Fact]
    public async Task APlaceGetsItsMethodsUnderIt()
    {
        var (text, reports) = await TranslateAsync($"before\ncrash of app.x: #PF page fault at +0x1a of build {Build}, address 0x8\n  its last line\n");
        Assert.Equal($"before\ncrash of app.x: #PF page fault at +0x1a of build {Build}, address 0x8\n    at Inner in /a/B.cs:7\n    inlined in Outer in /a/C.cs:20\n  its last line\n", text);
        Assert.Equal((1, 1), (reports.Places, reports.Found));
    }

    [Theory]
    [InlineData($"at +0x1a of build {Other}", $"(no program of build {Other} here", 1)]
    [InlineData($"at +0xffff of build {Build}", "(program has nothing there)", 1)]
    [InlineData("at +0x1a of build unknown", null, 0)]
    [InlineData("at +0x1a of build 0123", null, 0)]
    [InlineData($"at +0x1a of build {Build}0", null, 0)]
    [InlineData($"at +0x of build {Build}", null, 0)]
    [InlineData($"at +0x11112222333344445 of build {Build}", null, 0)]
    [InlineData("at 0x555512340000, address 0x8", null, 0)]
    [InlineData("", null, 0)]
    public async Task ADamagedOrUnknownPlaceIsNotNamed(string line, string? expected, int places)
    {
        var (text, reports) = await TranslateAsync(line + "\n");
        Assert.StartsWith(line + "\n" + (expected == null ? "" : "    " + expected), text, StringComparison.Ordinal);
        Assert.Equal((places, 0), (reports.Places, reports.Found));
        if (expected == null)
            Assert.Equal(line + "\n", text);
    }

    [Fact]
    public async Task SeveralPlacesInOneLineAreAllNamed()
    {
        var (_, reports) = await TranslateAsync($"+0x1a of build {Build} and +0x1a of build {Build}");
        Assert.Equal((2, 2), (reports.Places, reports.Found));
    }

    [Fact]
    public async Task WhatATerminalWouldActOnIsTakenOut()
    {
        var (text, _) = await TranslateAsync("\u001b[31mred\u001b[0m \u001b]0;title\u0007 tab\there \u009b2J\n");
        Assert.Equal("red ?]0;title? tab\there ?2J\n", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("[{}]")]
    [InlineData("""[{"Symbol":[{"FunctionName":"","FileName":"","Line":0}]}]""")]
    [InlineData("""[{"Symbol":[{"FunctionName":"A"}]}]""")]
    [InlineData("""[{"Symbol":[{"FunctionName":3,"FileName":"","Line":0}]}]""")]
    public void AnAnswerOfAnotherFormIsNone(string json) => Assert.Empty(CrashReports.Parse(json));

    [Fact]
    public void AnAnswerHasTheInnermostMethodFirst() => Assert.Equal([new SourcePlace("A", "/x.cs", 3), new SourcePlace("B", null, 0)],
        CrashReports.Parse("""[{"Address":"0x1","Symbol":[{"FunctionName":"A","FileName":"/x.cs","Line":3},{"FunctionName":"B","FileName":"","Line":0}]}]"""));

    [Fact]
    public void AProgramsBuildIsInItsNotes()
    {
        var file = Program();
        Assert.Equal(Build, ProgramFile.BuildOf(file));
        // Cut off anywhere, it has none or the same, and nothing is read beyond the end.
        for (var length = 0; length < file.Length; length++)
            Assert.Null(ProgramFile.BuildOf(file.AsSpan(0, length)));
        // A note whose sizes reach beyond its segment.
        foreach (var at in (int[])[NotesAt, NotesAt + 4, NotesAt + 20, NotesAt + 24])
        {
            var damaged = Program();
            BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(at), uint.MaxValue);
            Assert.Null(ProgramFile.BuildOf(damaged));
        }

        // A program header that says that the notes are elsewhere, or that there are more than there are.
        var elsewhere = Program();
        BinaryPrimitives.WriteUInt64LittleEndian(elsewhere.AsSpan(64 + 8), ulong.MaxValue);
        Assert.Null(ProgramFile.BuildOf(elsewhere));
        BinaryPrimitives.WriteUInt64LittleEndian(elsewhere.AsSpan(32), ulong.MaxValue - 8);
        Assert.Null(ProgramFile.BuildOf(elsewhere));
    }

    [Fact]
    public void TheCommandTakesAFileOrStandardInput()
    {
        Assert.True(DkCommandLine.TryParse(["symbolize", "serial.log", "--program", "x"], out var command, out _));
        Assert.Equal(("symbolize", "serial.log", "x"), (command!.Verb, command.Report, command.Program));
        Assert.True(DkCommandLine.TryParse(["symbolize"], out command, out _) && command!.Report == null);
        Assert.True(DkCommandLine.TryParse(["symbolize", "-"], out command, out _) && command!.Report == "-");
        foreach (var refused in (string[][])[["symbolize", "a", "b"], ["symbolize", "--arch", "x64"], ["symbolize", "--start"], ["symbolize", "--port", "1"], ["run", "--arch", "x64", "--program", "x"]])
            Assert.True(!DkCommandLine.TryParse(refused, out _, out var error) && error.Length != 0, string.Join(' ', refused));
    }

    private const int NotesAt = 64 + 56;

    // A header, one program header, and two notes: the subsystem's and the build's.
    private static byte[] Program()
    {
        var file = new byte[NotesAt + 20 + 12 + 4 + 8];
        "\u007fELF\u0002\u0001"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(32), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(56), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(64), 4);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(64 + 8), NotesAt);
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(64 + 32), (ulong)(file.Length - NotesAt));
        Note(file.AsSpan(NotesAt), 1, "abc\0"u8, [1, 2, 3]);
        Note(file.AsSpan(NotesAt + 20), 3, "GNU\0"u8, Convert.FromHexString(Build));
        return file;

        static void Note(Span<byte> at, uint type, ReadOnlySpan<byte> owner, ReadOnlySpan<byte> held)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)owner.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(at[4..], (uint)held.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(at[8..], type);
            owner.CopyTo(at[12..]);
            held.CopyTo(at[(12 + owner.Length)..]);
        }
    }

    private static async Task<(string Text, CrashReports Reports)> TranslateAsync(string input)
    {
        var reports = new CrashReports(build => build == Build ? "/out/program" : null,
            (file, address) => (file, address) == ("/out/program", 0x1AUL) ? [new SourcePlace("Inner", "/a/B.cs", 7), new SourcePlace("Outer", "/a/C.cs", 20)] : []);
        var output = new StringWriter { NewLine = "\n" };
        await reports.TranslateAsync(new StringReader(input), output);
        return (output.ToString(), reports);
    }
}
