using System.IO.Pipelines;
using System.Text;
using DotOS.Abi;
using DotOS.DeploySubsystem;
using DotOS.Interfaces;
using DotOS.PackageSubsystem;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.Persistence;
using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary><c>dk deploy</c> (#78): both ends of its line against each other, what comes on it that is none of it, and the file a package comes in.</summary>
[Collection(BlockCollection.Name)]
public sealed class DeployTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task APackageArrivesWholeOnceTheOwnerSaidYes()
    {
        var machine = new Machine { Answers = { Status.WouldBlock, Status.WouldBlock, Status.Ok } };
        var package = Bytes(100_000);
        var (isInstalled, said) = await DeployAsync(machine, package);
        Assert.True(isInstalled);
        Assert.Equal(["waiting for the owner's answer at the machine", "installed greeter 1.0.0"], said);
        Assert.Equal(package, machine.Package);
        // And another one on the same line.
        Assert.True((await DeployAsync(machine, Bytes(1))).IsInstalled);
        Assert.Single(machine.Package!);
    }

    /// <summary>What would be too long a silence of the other end.</summary>
    [Fact]
    public async Task TheOwnerMayTakeTheirTime()
    {
        var machine = new Machine();
        machine.Answers.AddRange(Enumerable.Repeat(Status.WouldBlock, 20));
        Assert.True((await DeployAsync(machine, Bytes(5000))).IsInstalled);
    }

    [Fact]
    public async Task ItIsSaidWhyNothingWasInstalled()
    {
        Assert.Equal((false, "not installed: the owner did not allow it"), Last(await DeployAsync(new Machine { Answers = { Status.MissingRights } }, Bytes(10))));
        Assert.Equal((false, "not installed: it is signed with another key"),
            Last(await DeployAsync(new Machine { Problem = "it is signed with another key" }, Bytes(10))));
        Assert.Equal((false, "not installed: the machine could not store it: status 8"), Last(await DeployAsync(new Machine { Room = 1000 }, Bytes(200_000))));
    }

    /// <summary>The one before was broken off, and its missing bytes swallow the request.</summary>
    [Fact]
    public async Task ABrokenOffDeploymentDoesNotStopTheNext()
    {
        var machine = new Machine();
        machine.Feed(Encoding.ASCII.GetBytes("DKDEPLOY 1 5000\nonly this"));
        Assert.Equal("send\n", machine.TakeAnswers());
        var (isInstalled, _) = await DeployAsync(machine, Bytes(3000));
        Assert.True(isInstalled);
        Assert.Equal(Bytes(3000), machine.Package);
    }

    [Fact]
    public void WhatIsNoRequestIsPassedOver()
    {
        var machine = new Machine();
        foreach (var line in (string[])["", "hello", "DKDEPLOY", "DKDEPLOY 1 ", "DKDEPLOY 1 0", "DKDEPLOY 1 -5", "DKDEPLOY 1 5 ", "DKDEPLOY 2 5",
            "DKDEPLOY 1 99999999999", "DKDEPLOY 1 5" + new string('0', 100), new string('x', 5000), "x DKDEPLOY 1 5"])
            machine.Feed(Encoding.ASCII.GetBytes(line + "\n"));
        Assert.Equal("", machine.TakeAnswers());
        var random = new Random(78);
        var noise = new byte[50_000];
        random.NextBytes(noise);
        machine.Feed(noise);
        Assert.Equal("", machine.TakeAnswers());
        machine.Feed("\nDKDEPLOY 1 5\nabcde"u8.ToArray());
        Assert.Equal("send\ndone greeter 1.0.0\n", machine.TakeAnswers());
        Assert.Equal("abcde"u8.ToArray(), machine.Package);
    }

    /// <summary>What the machine says goes to a terminal.</summary>
    [Fact]
    public async Task TheMachineCannotWriteToTheTerminal() =>
        Assert.Equal((false, "not installed: ?[2J"), Last(await DeployAsync(new Machine { Problem = "\u001b[2J" }, Bytes(10))));

    [Fact]
    public void ThePackageIsPutTogetherInAFile()
    {
        var disk = new PersistenceHarness(ServiceRoles.AppFiles);
        var inbox = new PackageInbox(disk.With(ServiceRoles.AppFiles));
        var package = Bytes(200_000);
        Assert.Equal(Status.InvalidArgument, inbox.Begin(0));
        Assert.Equal(Status.InvalidArgument, inbox.Begin(IPackages.MaxDeployBytes + 1));
        Assert.Equal(Status.InvalidArgument, inbox.Add([1]));
        Assert.Equal(Status.InvalidArgument, inbox.End(out _));

        // One that never gets whole, and then a shorter one.
        Assert.Equal(Status.Ok, inbox.Begin(300_000));
        Assert.Equal(Status.Ok, inbox.Add(new byte[299_999]));
        Assert.Equal(Status.Ok, inbox.Begin((ulong)package.Length));
        for (var at = 0; at < package.Length; at += 500)
            Assert.Equal(Status.Ok, inbox.Add(package.AsSpan(at, Math.Min(500, package.Length - at))));
        Assert.Equal(Status.Ok, inbox.End(out var file));
        var read = new byte[package.Length + 1];
        file!.Seek(0);
        Assert.Equal(Status.Ok, file.Read(read, out var count));
        Assert.Equal(package, read[..count]);
        inbox.Discard();
        Assert.Empty(disk.Names());

        Assert.Equal(Status.Ok, inbox.Begin(10));
        Assert.Equal(Status.InvalidArgument, inbox.Add(new byte[11]));
        Assert.Empty(disk.Names());
        Assert.Equal(Status.Ok, inbox.Begin(10));
        Assert.Equal(Status.Ok, inbox.Add(new byte[9]));
        Assert.Equal(Status.InvalidArgument, inbox.End(out _));
        Assert.Empty(disk.Names());
    }

    /// <summary>As with a machine that is being started (#205): its firmware reads the first request, and then several wait for Deploy.</summary>
    [Fact]
    public async Task AMachineThatIsStartingIsAskedAgain()
    {
        var machine = new Machine { IsStarting = true };
        for (var i = 0; i < 40; i++)
            machine.Answers.Add(Status.WouldBlock);
        var package = Bytes(40_000);
        var (isInstalled, said) = await DeployAsync(machine, package, TimeSpan.FromMilliseconds(100));
        Assert.True(isInstalled, string.Join('\n', said));
        Assert.Equal(package, machine.Package);
    }

    private static (bool, string) Last((bool IsInstalled, List<string> Said) result) => (result.IsInstalled, result.Said[^1]);

    private static byte[] Bytes(int count)
    {
        var bytes = new byte[count];
        new Random(count).NextBytes(bytes);
        return bytes;
    }

    private static async Task<(bool IsInstalled, List<string> Said)> DeployAsync(Machine machine, byte[] package, TimeSpan? askAgainAfter = null)
    {
        var said = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var (line, serving) = machine.Connect(stop.Token);
        var isInstalled = await Deployer.DeployAsync(line, package, said.Add, Cancellation, askAgainAfter).WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        await stop.CancelAsync();
        await serving;
        return (isInstalled, said);
    }

    // The Deploy subsystem's loop around its receiver, in a time that passes quickly, and Package behind it.
    private sealed class Machine : IDeployTarget
    {
        private readonly DeployReceiver _receiver;
        private readonly StringBuilder _answers = new();
        private readonly List<byte> _package = [];
        private ulong _now = 1;

        public Machine() => _receiver = new DeployReceiver(this, line => _answers.Append(line).Append('\n'));

        /// <summary>What the owner says, one for each time it is asked for; Ok after that.</summary>
        public List<Status> Answers { get; } = [];

        public string Problem { get; init; } = "";

        public int Room { get; init; } = int.MaxValue;

        /// <summary>What comes first is lost, and then nobody reads for a while.</summary>
        public bool IsStarting { get; init; }

        public byte[]? Package { get; private set; }

        public void Feed(byte[] data) => _receiver.Feed(data, _now);

        public string TakeAnswers()
        {
            var answers = _answers.ToString();
            _answers.Clear();
            return answers;
        }

        public (Stream Line, Task Serving) Connect(CancellationToken cancellation)
        {
            var toMachine = new Pipe();
            var fromMachine = new Pipe();
            return (new Duplex(fromMachine.Reader.AsStream(), toMachine.Writer.AsStream()), ServeAsync());

            async Task ServeAsync()
            {
                var input = toMachine.Reader.AsStream();
                var buffer = new byte[IByteStream.MaxBytes];
                if (IsStarting)
                {
                    toMachine.Reader.AdvanceTo((await toMachine.Reader.ReadAsync(cancellation)).Buffer.End);
                    await Task.Delay(500, cancellation);
                }

                var read = input.ReadAsync(buffer, cancellation).AsTask();
                try
                {
                    while (true)
                    {
                        if (await Task.WhenAny(read, Task.Delay(5, cancellation)) == read)
                        {
                            Feed(buffer[..await read]);
                            read = input.ReadAsync(buffer, cancellation).AsTask();
                        }
                        else
                        {
                            _now += 1_000_000_000;
                            _receiver.Look(_now);
                        }

                        if (_answers.Length != 0)
                            await fromMachine.Writer.WriteAsync(Encoding.Latin1.GetBytes(TakeAnswers()), cancellation);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        Status IDeployTarget.Begin(ulong length)
        {
            _package.Clear();
            if (Answers.Count == 0)
                return Status.Ok;
            var answer = Answers[0];
            Answers.RemoveAt(0);
            return answer;
        }

        Status IDeployTarget.Part(ReadOnlySpan<byte> data)
        {
            _package.AddRange(data);
            return _package.Count > Room ? Status.QuotaExceeded : Status.Ok;
        }

        Status IDeployTarget.End(out string name, out string version, out string problem)
        {
            (name, version, problem) = ("greeter", "1.0.0", Problem);
            Package = [.. _package];
            return Problem.Length == 0 ? Status.Ok : Status.MissingRights;
        }
    }

    private sealed class Duplex(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => output.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => output.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => input.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => output.WriteAsync(buffer, cancellationToken);
    }
}
