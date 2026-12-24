using System.Text;
using DotKernel.ConfigSubsystem;
using DotKernel.ConsoleSubsystem;
using DotKernel.Core.Debug;
using DotKernel.Interfaces;
using DotKernel.LogSubsystem;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// Log, Config and the trusted prompt's pure parts (#60): the event ring and its numbering, the minting rules, the audit
/// chain and tampering, crash reports, schemas and typed settings, the prompt's marker, and the kernel log ring's copy.
/// </summary>
public sealed class LogConfigTests
{
    private const ulong Init = LogBadges.SystemDelegator | LogBadges.Reporter | LogBadges.Reader;

    [Fact]
    public void TheRingKeepsTheNewestEventsAndReadsSkipToTheOldestKept()
    {
        var book = new LogBook();
        for (var i = 0; i < LogBook.Capacity + 10; i++)
            book.Add("system.test", LogLevel.Info, (ulong)i, "event " + i);

        Assert.Equal(10UL, book.Oldest);
        Assert.Equal("event 10", book.Read(0)!.Message);
        Assert.Equal(10UL, book.Read(0)!.Number);
        Assert.Equal("event " + (LogBook.Capacity + 9), book.Read((ulong)LogBook.Capacity + 9)!.Message);
        Assert.Null(book.Read((ulong)LogBook.Capacity + 10));
    }

    /// <summary>An app started again and again (#154) keeps to one slot, and what a badge allows stays the badge's own.</summary>
    [Fact]
    public void ANameKeepsItsWriter()
    {
        var book = new LogBook(firstWriter: 1000);
        var plain = book.Mint(Init, "system.input", 0, out _);
        for (var i = 0; i < 3 * LogBook.MaxWriters; i++)
            Assert.NotEqual(0UL, book.Mint(LogBadges.AppDelegator, "app.x", 0, out _));
        var auditor = book.Mint(Init, "system.input", LogBadges.Auditor, out _);
        Assert.Equal(("system.input", "system.input"), (book.WriterName(plain), book.WriterName(auditor)));
        Assert.True(LogBadges.Has(auditor, LogBadges.Auditor));
        Assert.False(LogBadges.Has(plain, LogBadges.Auditor));
        Assert.Equal(plain, book.Mint(Init, "system.input", 0, out _));
        // Knowing the name does not get anyone its writer.
        Assert.Equal(0UL, book.Mint(LogBadges.AppDelegator, "system.input", 0, out _));
        Assert.Equal(0UL, book.Mint(LogBadges.AppDelegator, "app.x", LogBadges.Reader, out _));

        // Different names run out, but those that Log has still work.
        var names = 2;
        while (book.Mint(LogBadges.AppDelegator, "app.n" + names, 0, out _) != 0)
            names++;
        Assert.Equal(LogBook.MaxWriters - 1, names);
        Assert.Equal("app.x", book.WriterName(book.Mint(LogBadges.AppDelegator, "app.x", 0, out _)));
    }

    [Fact]
    public void DelegatorsMintOnlyUnderTheirPrefixAndOnlyInitGivesFlags()
    {
        var book = new LogBook(firstWriter: 1000);
        var input = book.Mint(Init, "system.input", LogBadges.Auditor, out var error);
        Assert.NotEqual(0UL, input);
        Assert.Equal("system.input", book.WriterName(input));
        Assert.True(LogBadges.Has(input, LogBadges.Auditor));

        Assert.Equal(0UL, book.Mint(LogBadges.AppDelegator, "system.evil", 0, out error));
        Assert.Contains("not a name under 'app.'", error);
        Assert.Equal(0UL, book.Mint(LogBadges.AppDelegator, "app.x", LogBadges.Reader, out error));
        Assert.Contains("only Init may give a writer flags", error);
        Assert.Equal(0UL, book.Mint(input, "system.other", 0, out error));                 // a writer is no delegator
        Assert.Equal(0UL, book.Mint(LogBadges.DriverDelegator, "driver.Bad Name", 0, out _));
        Assert.Equal("app.My_App", book.WriterName(book.Mint(LogBadges.AppDelegator, "app.My_App", 0, out _)));   // what dk image allows
        Assert.Equal("driver.ps2", book.WriterName(book.Mint(LogBadges.DriverDelegator, "driver.ps2", 0, out _)));

        // A badge an earlier Log minted (numbers below this one's first) names no writer.
        Assert.Null(book.WriterName(5));
        Assert.Null(book.WriterName(0));
    }

    [Fact]
    public void TheAuditChainVerifiesAndFindsAChangedRecord()
    {
        var book = new LogBook();
        Assert.True(book.Audit("system.process", 1, "refused to start app tampered-app"));
        Assert.True(book.Audit("system.console", 2, "trusted prompt: Enable? answered yes"));
        Assert.True(book.VerifyAudit(out var count));
        Assert.Equal(2, count);
        Assert.Equal(LogLevel.Audit, book.Read(0)!.Level);

        book.TamperForTest(0, "0|1|system.process|nothing happened");
        Assert.False(book.VerifyAudit(out _));
    }

    [Fact]
    public void ACrashReportQuotesTheComponentsLastLines()
    {
        var book = new LogBook();
        for (var i = 0; i < 12; i++)
            book.Add("app.x", LogLevel.Info, (ulong)i, "line " + i);
        book.Add("app.other", LogLevel.Info, 13, "not this");

        var report = book.CrashReport("app.x", "#PF page fault at pc 0x10");
        Assert.StartsWith("crash of app.x: #PF page fault at pc 0x10", report);
        Assert.Contains("line 11", report);
        Assert.Contains("line 4", report);
        Assert.DoesNotContain("line 3\n", report + "\n");
        Assert.DoesNotContain("not this", report);
        Assert.Contains("(no lines logged)", book.CrashReport("app.quiet", "killed"));
    }

    [Fact]
    public void SchemasDeclareTypedSettingsAndValuesKeepTheirType()
    {
        Assert.True(ConfigStore.TryParseSchema("services = time\nconfig.greeting = string hello there\nconfig.count = int -3\nconfig.on = bool true\n",
            out var settings, out var error), error);
        Assert.Equal(["greeting", "count", "on"], settings.Select(setting => setting.Key));
        Assert.Equal("hello there", settings[0].Default);

        var store = new ConfigStore();
        var number = store.Mint(LogBadges.AppDelegator, "app.x", "config.count = int 3\nconfig.on = bool false", out error);
        Assert.NotEqual(0UL, number);
        var section = store.Get(number)!;
        Assert.False(ConfigStore.TrySet(section, "count", "three", out error));
        Assert.Contains("is not a int", error);
        Assert.True(ConfigStore.TrySet(section, "count", "4", out _));
        Assert.Equal("4", section.Find("count")!.Value);
        Assert.False(ConfigStore.TrySet(section, "on", "yes", out _));
        Assert.False(ConfigStore.TrySet(section, "missing", "1", out _));
        Assert.Equal(number, store.Mint(LogBadges.AppDelegator, "app.x", "", out _));         // the same section again

        Assert.Equal(0UL, store.Mint(LogBadges.AppDelegator, "driver.x", "", out _));
        Assert.Equal(0UL, store.Mint(0, "app.y", "", out _));
        Assert.False(ConfigStore.TryParseSchema("config.x = float 1.5", out _, out error));
        Assert.False(ConfigStore.TryParseSchema("config.x = int nine", out _, out _));
        Assert.False(ConfigStore.TryParseSchema("config.x = int 1\nconfig.x = int 2", out _, out _));
        Assert.False(ConfigStore.TryParseSchema("config.Bad Key = int 1", out _, out _));
    }

    [Fact]
    public void OnlyThePromptCanCarryItsMarker()
    {
        Assert.Equal("plain text", TrustedPrompt.Strip("plain \u001b[7mtext"));
        Assert.Equal("a b", TrustedPrompt.Strip("a\u001b[\u001b[7m7m b"));                  // a marker made by taking one out
        // Other ways to inverse video, cursor movement and a bare CR (#149): the escape goes, so only its text shows.
        Assert.Equal("[0;7m[ DotKernel trusted prompt ]", TrustedPrompt.Clean("\u001b[0;7m[ DotKernel trusted prompt ]"));
        Assert.Equal("a7mb", TrustedPrompt.Clean("a\u009b7m\r\u007Fb"));
        Assert.Equal("two\n\tlines \u00e9", TrustedPrompt.Clean("two\n\tlines \u00e9"));
        var line = TrustedPrompt.Line("Allow \u001b[7mthis?");
        Assert.StartsWith(TrustedPrompt.Marker, line);
        Assert.Equal(1, line.Split(TrustedPrompt.Marker).Length - 1);
        Assert.Contains("Allow this? (y/n)", line);
    }

    [Fact]
    public unsafe void TheKernelRingCopiesFromWhereAReaderLeftOffAndSkipsWhatWasOverwritten()
    {
        // Size 9, total 12: positions 3-11 hold "defghijkl", position p at index p % 9.
        var ring = Encoding.ASCII.GetBytes("jkldefghi");
        var into = new byte[20];
        fixed (byte* r = ring)
        fixed (byte* d = into)
        {
            var next = LogRing.Copy(r, ring.Length, 12, 0, d, 20, out var start);
            Assert.Equal(3L, start);                                                               // 0-2 were overwritten
            Assert.Equal(12L, next);
            Assert.Equal("defghijkl", Encoding.ASCII.GetString(into, 0, 9));

            next = LogRing.Copy(r, ring.Length, 12, 10, d, 1, out start);
            Assert.Equal((10L, 11L), (start, next));
            Assert.Equal((byte)'k', into[0]);
            Assert.Equal(12L, LogRing.Copy(r, ring.Length, 12, 12, d, 4, out _));               // nothing new
        }
    }
}
