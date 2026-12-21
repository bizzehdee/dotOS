using System.Collections.Immutable;
using System.Reflection;
using DotKernel.IpcGenerator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// The IPC generator (#46): every rule is reported, and a valid interface's proxy and dispatcher, compiled with the
/// runtime's own pure IPC code and a loopback client, carry every kind of value there and back.
/// </summary>
public sealed class IpcGeneratorTests
{
    private const string Header = "using DotKernel.Abi; using DotKernel.Ipc; ";

    public static TheoryData<string, string> Rejected => new()
    {
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] Status M(double d); }", "DK1001" },
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] Status M(object o); }", "DK1001" },
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] Status M(out System.ReadOnlySpan<byte> b); }", "DK1001" },
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] int M(); }", "DK1002" },
        { "[IpcInterface(Protocol = 1)] public interface IS { Status M(); }", "DK1003" },
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] Status A(); [IpcMethod(1)] Status B(); }", "DK1003" },
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] Status M(Endpoint a, Endpoint b, Endpoint c, Endpoint d, Endpoint e); }", "DK1004" },
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] Status M<T>(int x); }", "DK1005" },
        { "[IpcInterface(Protocol = 1)] public interface IS { [IpcMethod(1)] Status M(ref int x); }", "DK1005" },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public void ReportsEachRule(string code, string id)
    {
        var (diagnostics, generated) = Run(Header + code);
        Assert.Contains(diagnostics, d => d.Id == id && d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(generated);
    }

    [Fact]
    public void ProxiesAndDispatchersCarryEveryKindOfValueThereAndBack()
    {
        const string service = """
            using System;
            using DotKernel.Abi;
            using DotKernel.Ipc;

            namespace Sample
            {
                public enum Mood : byte { Low = 1, High = 250 }

                [IpcInterface(Protocol = 0x4242)]
                public interface IEcho
                {
                    [IpcMethod(1)] Status Numbers(int a, ulong b, short c, sbyte d, bool e, char f, Mood g, out long sum, out Mood mood);
                    [IpcMethod(2)] Status Texts(string text, byte[] bytes, ReadOnlySpan<byte> span, out string upper, out byte[] joined);
                    [IpcMethod(3)] Status Handles(Endpoint endpoint, Notification notification, out MemoryObject memory);
                    [IpcMethod(4)] Status Refuse(ulong status);
                    [IpcMethod(5)] Status Keywords(int @event, out int @class);
                    [IpcMethod(6)] Status Any(Capability capability, out Capability copy);
                }

                public sealed class Echo : IEcho
                {
                    public Status Numbers(int a, ulong b, short c, sbyte d, bool e, char f, Mood g, out long sum, out Mood mood)
                    {
                        sum = a + (long)b + c + d + (e ? 1 : 0) + f + (byte)g;
                        mood = g;
                        return Status.Ok;
                    }

                    public Status Texts(string text, byte[] bytes, ReadOnlySpan<byte> span, out string upper, out byte[] joined)
                    {
                        upper = text.ToUpperInvariant();
                        joined = new byte[bytes.Length + span.Length];
                        bytes.CopyTo(joined, 0);
                        span.CopyTo(joined.AsSpan(bytes.Length));
                        return Status.Ok;
                    }

                    public Status Handles(Endpoint endpoint, Notification notification, out MemoryObject memory)
                    {
                        memory = new MemoryObject(endpoint.Handle + notification.Handle);
                        return Status.Ok;
                    }

                    public Status Refuse(ulong status) => (Status)status;

                    public Status Keywords(int @event, out int @class)
                    {
                        @class = -@event;
                        return Status.Ok;
                    }

                    public Status Any(Capability capability, out Capability copy)
                    {
                        copy = new Capability(capability.Handle * 2);
                        return Status.Ok;
                    }
                }

                public static class Harness
                {
                    public static string Run()
                    {
                        DotKernel.Ipc.IpcClient.Server = new EchoDispatcher(new Echo());
                        var echo = new EchoProxy(new Endpoint(5));
                        var results = new System.Collections.Generic.List<string>();
                        results.Add(echo.Numbers(-3, ulong.MaxValue - 1, short.MinValue, sbyte.MaxValue, true, 'q', Mood.High, out var sum, out var mood) + " " + sum + " " + mood);
                        results.Add(echo.Texts("héllo wörld", new byte[] { 1, 2, 3 }, new byte[] { 4, 5 }, out var upper, out var joined) + " " + upper + " " + string.Join(",", joined));
                        results.Add(echo.Texts(new string('x', 600), Array.Empty<byte>(), default, out _, out _).ToString());
                        results.Add(echo.Handles(new Endpoint(7), new Notification(11), out var memory) + " " + memory.Handle);
                        results.Add(echo.Refuse((ulong)Status.QuotaExceeded).ToString());
                        results.Add(echo.Keywords(9, out var @class) + " " + @class);
                        results.Add(echo.Any(new Capability(13), out var copy) + " " + copy.Handle);
                        DotKernel.Ipc.IpcClient.RefuseRepliesWith = Status.InvalidHandle;
                        results.Add(echo.Handles(new Endpoint(7), new Notification(11), out var refused) + " " + refused.Handle);
                        DotKernel.Ipc.IpcClient.RefuseRepliesWith = Status.Ok;
                        return string.Join("|", results);
                    }
                }
            }
            """;

        var (diagnostics, generated) = Run(service);
        Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Single(generated);

        var root = RepositoryRoot();
        var sources = new[]
        {
            service,
            generated[0],
            File.ReadAllText(Path.Combine(root, "src/Abi/Status.cs")),
            File.ReadAllText(Path.Combine(root, "src/User/Runtime/Ipc/IpcWire.cs")),
            File.ReadAllText(Path.Combine(root, "src/User/Runtime/Ipc/IpcMessage.cs")),
            File.ReadAllText(Path.Combine(root, "src/User/Runtime/Ipc/Handles.cs")),
            File.ReadAllText(Path.Combine(root, "src/User/Runtime/Ipc/Attributes.cs")),
            Loopback,
        };
        var assembly = Load(sources);
        var result = (string)assembly.GetType("Sample.Harness")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal(
            "Ok " + (-3L + unchecked((long)(ulong.MaxValue - 1)) + short.MinValue + sbyte.MaxValue + 1 + 'q' + 250) + " High"
            + "|Ok HÉLLO WÖRLD 1,2,3,4,5"
            + "|InvalidArgument"
            + "|Ok 18"
            + "|QuotaExceeded"
            + "|Ok -9"
            + "|Ok 26"
            + "|InvalidHandle 0",
            result);
    }

    // A client that hands each request straight to one dispatcher, as IpcServer would, in place of the kernel.
    private const string Loopback = """
        namespace DotKernel.Ipc
        {
            using DotKernel.Abi;

            public interface IIpcDispatcher
            {
                ushort Protocol { get; }

                Status Dispatch(ushort method, ref IpcReader request, ref IpcWriter reply);
            }

            public static class IpcClient
            {
                public static IIpcDispatcher Server;

                // Not Ok: every reply is replaced by one carrying only this status, as IpcServer answers a reply the
                // kernel refused (#124).
                public static Status RefuseRepliesWith;

                public static Status Call(Endpoint endpoint, ulong label, ref IpcWriter request, out IpcReader reply)
                {
                    reply = default;
                    if (request.Overflowed)
                        return Status.InvalidArgument;
                    var incoming = default(IpcReader);
                    incoming.From(ref request, label);
                    var outgoing = new IpcWriter();
                    var status = IpcWire.Protocol(label) != Server.Protocol ? Status.NotImplemented : Server.Dispatch(IpcWire.Method(label), ref incoming, ref outgoing);
                    if (incoming.Failed)
                    {
                        status = Status.InvalidArgument;
                        outgoing.Clear();
                    }

                    if (RefuseRepliesWith != Status.Ok)
                    {
                        outgoing.Clear();
                        status = RefuseRepliesWith;
                    }

                    reply.From(ref outgoing, (ulong)status);
                    return Status.Ok;
                }
            }
        }
        """;

    private static (ImmutableArray<Diagnostic> Diagnostics, string[] Generated) Run(string code)
    {
        var root = RepositoryRoot();
        var trees = new[]
        {
            Parse(code),
            Parse(File.ReadAllText(Path.Combine(root, "src/Abi/Status.cs"))),
            Parse(File.ReadAllText(Path.Combine(root, "src/User/Runtime/Ipc/Handles.cs"))),
            Parse(File.ReadAllText(Path.Combine(root, "src/User/Runtime/Ipc/Attributes.cs"))),
        };
        var compilation = CSharpCompilation.Create("Snippet", trees, References(), Options());
        var driver = CSharpGeneratorDriver.Create(new IpcGenerator.IpcGenerator()).RunGenerators(compilation, TestContext.Current.CancellationToken);
        var result = driver.GetRunResult();
        return (result.Diagnostics, result.GeneratedTrees.Select(t => t.ToString()).ToArray());
    }

    private static Assembly Load(string[] sources)
    {
        var compilation = CSharpCompilation.Create("Loopback" + Guid.NewGuid().ToString("N"), sources.Select(Parse), References(), Options());
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        return Assembly.Load(stream.ToArray());
    }

    private static SyntaxTree Parse(string code) => CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview));

    private static IEnumerable<MetadataReference> References() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));

    private static CSharpCompilationOptions Options() => new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true);

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Kernel")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("the repository root was not found above the test's directory");
    }
}
