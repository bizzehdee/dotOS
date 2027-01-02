using DotOS.Tools.Dk;
using DotOS.User.Runtime;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary><c>dk test</c> (#208) with a made-up machine: each way that it ends, and what counts for the tests' own words.</summary>
public sealed class SystemTestsTests
{
    private const string Up = "user deploy: listening on dotos.deploy\n";
    private const string Question = "[dotOS] Let a computer install apps? (y/n) ";
    private static readonly TestedPackage App = new("t.dkpkg", IsDriver: false);
    private static readonly TestedPackage Driver = new("t.dkpkg", IsDriver: true);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(60);
    private readonly List<string> _said = [];

    [Fact]
    public async Task AnAppIsInstalledStartedAndPasses()
    {
        var machine = new Machine { OnRun = ["user tests: test passed: one\nuser tests: tests: 1 passed, 0 failed\n", "tests ended with status 0\n"] };
        Assert.Equal(TestOutcome.Passed, await RunAsync(machine, App));
        Assert.Equal(["y\r", "run tests\r"], machine.Typed);
        Assert.Equal(["passed: one", "1 passed, 0 failed"], _said);
    }

    [Fact]
    public async Task ADriverIsNotStartedByHand()
    {
        var machine = new Machine { OnInstall = "user tests: test passed: one\nuser tests: tests: 1 passed, 0 failed\n" };
        Assert.Equal(TestOutcome.Passed, await RunAsync(machine, Driver));
        Assert.DoesNotContain(machine.Typed, typed => typed.StartsWith("run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhatTheTestsNeedIsStartedFirst()
    {
        var machine = new Machine { OnRun = ["user tests: tests: 1 passed, 0 failed\n"] };
        Assert.Equal(TestOutcome.Passed, await RunAsync(machine, new TestedPackage("first.dkpkg", IsDriver: false), App));
        Assert.Equal(["y\r", "run first\r", "run tests\r"], machine.Typed);
    }

    [Theory]
    [InlineData("user tests: test failed: one: why\nuser tests: tests: 1 passed, 1 failed\n", TestOutcome.Failed, "1 passed, 1 failed")]
    [InlineData("user tests: tests: 0 passed, 0 failed\n", TestOutcome.Failed, "0 passed, 0 failed")]
    [InlineData("user tests: test passed: one\ntests ended with status 0\n", TestOutcome.Crashed, "tests ended before its tests did")]
    [InlineData("user log: crash of app.tests: #PF\n", TestOutcome.Crashed, "tests crashed")]
    [InlineData("tests was ended by a fault or by the system\n", TestOutcome.Crashed, "tests crashed")]
    [InlineData("user tests: tests: 1 passed, 0 failed\nuser log: crash of app.tests: #PF\n", TestOutcome.Crashed, "tests crashed")]
    [InlineData("panic: bad\n", TestOutcome.SystemStopped, "the system stopped")]
    [InlineData("dk> tests: 1 passed, 0 failed\nuser other: tests: 1 passed, 0 failed\n", TestOutcome.TimedOut, "tests did not finish in 6 seconds")]
    [InlineData("user tests: panic: is only a word\n", TestOutcome.TimedOut, "tests did not finish in 6 seconds")]
    public async Task EachEndHasItsOutcome(string output, TestOutcome expected, string said)
    {
        Assert.Equal(expected, await RunAsync(new Machine { OnRun = [output] }, TimeSpan.FromSeconds(6), App));
        Assert.Equal(said, _said[^1]);
    }

    [Fact]
    public async Task AMachineThatEndsIsNoPass()
    {
        Assert.Equal(TestOutcome.SystemStopped, await RunAsync(new Machine { OnRun = ["user tests: test passed: one\n", null] }, App));
        Assert.Equal("the machine ended", _said[^1]);
        Assert.Equal(TestOutcome.SystemStopped, await RunAsync(new Machine { OnStart = null }, App));
    }

    [Fact]
    public async Task ADriverWithoutADeviceIsNamed()
    {
        Assert.Equal(TestOutcome.TimedOut, await RunAsync(new Machine(), TimeSpan.FromSeconds(4), Driver));
        Assert.Equal("tests got no device: is it among --devices?", _said[^1]);
    }

    [Fact]
    public async Task ARefusedPackageIsNamed()
    {
        Assert.Equal(TestOutcome.NothingTested, await RunAsync(new Machine { Refusal = "not installed: why" }, App));
        Assert.Equal("a package was not installed: not installed: why", _said[^1]);
    }

    /// <summary>A yes that was too early or got lost is given again, but not for ever.</summary>
    [Fact]
    public async Task AQuestionIsAnsweredUntilItCounts()
    {
        var machine = new Machine { LostAnswers = 1, OnRun = ["user tests: tests: 1 passed, 0 failed\n"] };
        Assert.Equal(TestOutcome.Passed, await RunAsync(machine, App));
        Assert.Equal(["y\r", "y\r", "run tests\r"], machine.Typed);
        machine = new Machine { LostAnswers = 9 };
        Assert.Equal(TestOutcome.TimedOut, await RunAsync(machine, TimeSpan.FromSeconds(20), App));
        Assert.Equal(["y\r", "y\r", "y\r"], machine.Typed);
    }

    /// <summary>It may come in any pieces, and behind something that the shell began to write.</summary>
    [Fact]
    public void LinesAreFoundInWhateverPiecesTheyCome()
    {
        var report = new TestReport();
        foreach (var c in "dk> run teuser tests: tests: 2 passed, 0 failed\r\nsts\r\n" + Question + "user x: y\r\nyes\r\n" + Question + "yes\r\n")
            report.Add(c.ToString());
        var from = 0;
        Assert.Equal((2, 0), TestReport.Result(Assert.Single(report.LinesOf("tests", ref from))));
        Assert.Empty(report.LinesOf("tests", ref from));
        Assert.Equal((2, 1), (report.Asked, report.Answered));
    }

    [Theory]
    [InlineData("tests: 1 passed, 0 failed.")]
    [InlineData(" tests: 1 passed, 0 failed")]
    [InlineData("tests: 1 passed, -1 failed")]
    [InlineData("tests: 99999999999 passed, 0 failed")]
    [InlineData("")]
    public void AnotherLineIsNoResult(string line) => Assert.Null(TestReport.Result(line));

    /// <summary>The runtime's class and dk agree on each line.</summary>
    [Fact]
    public void ATestRunSaysWhatIsRead()
    {
        var lines = new List<string>();
        var run = new TestRun(lines.Add);
        Assert.Equal(1, run.Finish());
        run.Run("a", () => { });
        Assert.Equal(0, run.Finish());
        run.Run("b", () => TestRun.Check(false, "why"));
        Assert.Equal(1, run.Finish());
        Assert.Equal(["tests: 0 passed, 0 failed", "test passed: a", "tests: 1 passed, 0 failed", "test failed: b: why", "tests: 1 passed, 1 failed"], lines);
        Assert.Equal((1, 1), TestReport.Result(lines[^1]));
    }

    [Fact]
    public void TheCommandIsParsed()
    {
        Assert.True(DkCommandLine.TryParse(["test", "T", "--arch", "x64"], out var command, out _));
        Assert.Equal(("T", "x64", TimeSpan.FromSeconds(300)), (command!.Project, command.Arch, command.Tests!.Limit));
        Assert.True(DkCommandLine.TryParse(["test", "--with", "A", "--with", "B", "T", "--arch", "riscv64", "--devices", "edu", "--timeout", "7"], out command, out _));
        Assert.Equal(("A B", TimeSpan.FromSeconds(7), "edu"), (string.Join(' ', command!.Tests!.With), command.Tests.Limit, Assert.Single(command.Machine!.Devices).Name));
        foreach (var refused in (string[][])[["test", "--arch", "x64"], ["test", "T"], ["test", "T", "--arch", "all"], ["test", "T", "--arch", "x64", "--timeout", "0"], ["test", "T", "--arch", "x64", "--disk", "d"],
            ["test", "T", "U", "--arch", "x64"], ["run", "--arch", "x64", "--timeout", "5"], ["run", "--arch", "x64", "--with", "A"], ["image", "--devices", "edu"], ["test", "T", "--arch", "x64", "--deploy-port", "5"], ["test", "T", "--arch", "x64", "--print"]])
        {
            Assert.False(DkCommandLine.TryParse(refused, out _, out var error), string.Join(' ', refused));
            Assert.NotEqual("", error);
        }
    }

    private Task<TestOutcome> RunAsync(Machine machine, params TestedPackage[] packages) => RunAsync(machine, Long, packages);

    private Task<TestOutcome> RunAsync(Machine machine, TimeSpan limit, params TestedPackage[] packages) => new SystemTests(machine, _said.Add).RunAsync(packages, limit);

    private sealed class Machine : ITestMachine
    {
        private readonly Queue<string?> _output = new();
        private TaskCompletionSource? _yes;
        private bool _isStarted;

        public string? OnStart { get; init; } = Up;

        public string OnInstall { get; init; } = "";

        /// <summary>What comes once the tests are started; null for the end of the machine.</summary>
        public string?[] OnRun { get; init; } = [];

        public string? Refusal { get; init; }

        public int LostAnswers { get; set; }

        public List<string> Typed { get; } = [];

        public async Task<string?> ReadAsync(TimeSpan patience)
        {
            if (!_isStarted)
                _output.Enqueue(OnStart);
            _isStarted = true;
            if (_output.Count != 0)
                return _output.Dequeue();
            await Task.Delay(patience, TestContext.Current.CancellationToken);
            return "";
        }

        public Task TypeAsync(string text)
        {
            Typed.Add(text);
            if (text == "y\r" && LostAnswers-- <= 0)
            {
                _output.Enqueue("yes\n");
                _yes?.TrySetResult();
            }
            else if (text == "run tests\r")
            {
                _output.Enqueue("dk> run tests\n");
                foreach (var each in OnRun)
                    _output.Enqueue(each);
            }

            return Task.CompletedTask;
        }

        public async Task<(string? Name, string Problem)> InstallAsync(string package, CancellationToken cancellation)
        {
            if (_yes == null)
            {
                _yes = new TaskCompletionSource();
                _output.Enqueue(Question);
            }

            await _yes.Task.WaitAsync(cancellation);
            _output.Enqueue(OnInstall);
            return Refusal == null ? (package == "t.dkpkg" ? "tests" : "first", "") : (null, Refusal);
        }
    }
}
