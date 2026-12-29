using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.ShellSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Packages;

/// <summary>The shell's <c>trust</c> (#93), over a Package subsystem that only answers.</summary>
public sealed class TrustCommandsTests
{
    private const string Number = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789";

    private readonly FakePackages _packages = new();
    private readonly List<string> _lines = [];
    private readonly List<ulong> _closed = [];

    [Fact]
    public void ListsWhoIsTrustedAndWhatTheOwnerChanged()
    {
        _packages.Roots.AddRange([("Own", true, true), ("First", false, true), ("Second", false, false)]);
        Assert.Equal(["abcdef0123456789  Own (added)", "abcdef0123456789  First", "abcdef0123456789  Second (removed)"], Run("trust", "list"));
        _packages.Answer = Status.DeviceError;
        Assert.Contains("nobody is trusted", Assert.Single(Run("trust", "list")), StringComparison.Ordinal);
    }

    [Fact]
    public void AddsFromAFile()
    {
        Assert.Equal(["apps believe Own from now on"], Run("trust", "add", "/Home/my", "own.pem"));
        Assert.Equal([5UL], _closed);
        Assert.Equal(["there is no /nothing"], Run("trust", "add", "/nothing"));
        _packages.Answer = Status.InvalidArgument;
        Assert.Equal(["/Home/x was not added: it is no certificate"], Run("trust", "add", "/Home/x"));
        Assert.Equal([5UL, 5UL], _closed);
    }

    [Fact]
    public void RemovesAndRestoresByTheNumber()
    {
        Assert.Equal(["apps no longer believe First, from the next connection on"], Run("trust", "remove", "AB:CD:EF:01"));
        Assert.Equal(("abcdef01", false), _packages.Set);
        Assert.Equal(["apps believe First, from the next connection on"], Run("trust", "restore", "abcdef01"));
        Assert.Equal(("abcdef01", true), _packages.Set);
        _packages.Answer = Status.AlreadyExists;
        Assert.Equal(["First is removed already"], Run("trust", "remove", "abcdef01"));
        _packages.Answer = Status.NotFound;
        Assert.StartsWith("no authority", Assert.Single(Run("trust", "remove", "1")));
    }

    [Fact]
    public void AnythingElseShowsHowItIsUsed()
    {
        foreach (string[] words in new string[][] { ["trust"], ["trust", "add"], ["trust", "remove"], ["trust", "list", "x"], ["trust", "x", "y"], ["trust", "remove", "a", "b"] })
            Assert.StartsWith("usage: trust", Assert.Single(Run(words)));
    }

    private List<string> Run(params string[] words)
    {
        _lines.Clear();
        new TrustCommands(_packages, Open, file => _closed.Add(file.Handle), _lines.Add).Run(words);
        return _lines;
    }

    private static Status Open(string path, out Endpoint file)
    {
        file = new Endpoint(5);
        return path is "/Home/my own.pem" or "/Home/x" ? Status.Ok : Status.NotFound;
    }

    private sealed class FakePackages : IPackages
    {
        public List<(string Name, bool IsAdded, bool IsTrusted)> Roots { get; } = [];

        public Status Answer { get; set; }

        public (string, bool) Set { get; private set; }

        public Status RootAt(uint index, out string name, out string fingerprint, out bool isAdded, out bool isTrusted)
        {
            (name, isAdded, isTrusted) = index < Roots.Count ? Roots[(int)index] : ("", false, false);
            fingerprint = Number;
            return Answer != Status.Ok ? Answer : index < Roots.Count ? Status.Ok : Status.NotFound;
        }

        public Status AddRoot(Endpoint file, out string name, out string problem)
        {
            name = "Own";
            problem = Answer == Status.Ok ? "" : "it is no certificate";
            return Answer;
        }

        public Status SetRootTrusted(string fingerprint, bool isTrusted, out string name)
        {
            Set = (fingerprint, isTrusted);
            name = "First";
            return Answer;
        }

        public Status UseRoots(MemoryObject list, uint length) => throw new NotSupportedException();

        public Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue) => throw new NotSupportedException();

        public Status Install(Endpoint file, out string name, out string version, out string problem) => throw new NotSupportedException();

        public Status Rollback(string name, out string version) => throw new NotSupportedException();

        public Status Uninstall(string name, bool withData) => throw new NotSupportedException();

        public Status At(uint index, out string name, out string version, out string previous) => throw new NotSupportedException();

        public Status Program(string name, out MemoryObject program) => throw new NotSupportedException();

        public Status UseKey(string pem) => throw new NotSupportedException();

        public Status UsePrompt(Endpoint console) => throw new NotSupportedException();

        public Status BeginDeploy(ulong length) => throw new NotSupportedException();

        public Status DeployPart(ReadOnlySpan<byte> data) => throw new NotSupportedException();

        public Status EndDeploy(out string name, out string version, out string problem) => throw new NotSupportedException();
    }
}
