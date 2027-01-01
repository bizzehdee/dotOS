using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using DotOS.Abi;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>
/// <c>tools/gdb/dotos.py</c> (#191) in a real GDB for each architecture, over made-up objects in the memory of an app of which GDB has the program file:
/// what each type of C# is shown as, and that damaged memory gives a short message.
/// </summary>
public sealed class GdbPrettyPrinterTests
{
    private const string List = "DotOS_Corlib_System_Collections_Generic_List_1<String>";
    private const string Dictionary = "DotOS_Corlib_System_Collections_Generic_Dictionary_2<UInt64__String>";
    private const string Entry = "DotOS_Corlib_System_Collections_Generic_Dictionary_2_Entry<UInt64__String>";
    private const string Rights = "DotOS_Runtime_DotOS_Abi_Rights";
    private const string Node = "shell_DotOS_ShellSubsystem_DeviceNode";
    private const ulong Wild = 0xDEAD_0000;

    [Theory]
    [InlineData("x64")]
    [InlineData("arm64")]
    [InlineData("riscv64")]
    public async Task ValuesAreShownAsCSharpHasThem(string architecture)
    {
        var program = RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, architecture, "symbols", "shell"));
        var tables = await MethodTables(program, ["String", "Boxed_Int32", "Boxed_Bool", "Boxed_Char", "__Array<Int32>", Node, List, Dictionary]);
        var heap = new Heap();
        var one = heap.Text("one");
        var bell = heap.Text("a\u001B[2Jb\n\"ü\"");
        var texts = heap.Array(8, one, 0, bell, 0);
        var numbers = heap.Array(4, 1, 2, 3);
        var node = heap.Object(tables[Node]);
        var entries = heap.Entries((one, 7, -1), (0, 0, -3), (bell, 9, 0));
        (string Expression, string Expected)[] cases =
        [
            (Reference("String", one), "\"one\""),
            (Reference("String", heap.Text("")), "\"\""),
            (Reference("String", bell), "\"a\\u001b[2Jb\\n\\\"ü\\\"\""),
            (Reference("String", heap.Text("\uD800 \U0001F600 \u202E\\")), "\"\\ud800 \U0001F600 \\u202e\\\\\""),
            (Reference("__Array<String>", texts), "string[], 4 elements = {\"one\", null, \"a\\u001b[2Jb\\n\\\"ü\\\"\", null}"),
            (Reference("__Array<Int32>", numbers), "int[], 3 elements = {1, 2, 3}"),
            (Reference(List, heap.Object(tables[List], texts, 3)), "List<string>, 3 elements = {\"one\", null, \"a\\u001b[2Jb\\n\\\"ü\\\"\"}"),
            (Reference(List, heap.Object(tables[List], texts, 0)), "List<string>, 0 elements"),
            (Reference(Dictionary, heap.Object(tables[Dictionary], numbers, entries, 0, 3UL | 1UL << 32, 1)), "Dictionary<ulong, string>, 2 elements = {[7] = \"one\", [9] = \"a\\u001b[2Jb\\n\\\"ü\\\"\"}"),
            (Value("DotOS_Corlib_System_Span_1<Char>", heap.Words(one + 12, 3)), "Span<char>, 3 elements = {111 u'o', 110 u'n', 101 u'e'}"),
            (Value("DotOS_Corlib_System_Nullable_1<UInt64>", heap.Words(1, 42)), "42"),
            (Value("DotOS_Corlib_System_Nullable_1<UInt64>", heap.Words(0, 42)), "null"),
            (Value(Rights, heap.Words(3)), "Rights.Duplicate | Rights.Transfer"),
            (Value("DotOS_Runtime_DotOS_Abi_Status", heap.Words(12)), "Status.NotFound"),
            (Value("DotOS_Runtime_DotOS_Abi_Status", heap.Words(99)), "99"),
            (Reference("Object", heap.Object(tables["Boxed_Int32"], unchecked((uint)-5))), "boxed int = {value = -5}"),
            (Reference("Object", heap.Object(tables["Boxed_Bool"], 1)), "boxed bool = {value = true}"),
            (Reference("Object", heap.Object(tables["Boxed_Char"], 'x')), "boxed char = {value = 120 u'x'}"),
            (Reference("Object", heap.Object(tables["String"], 2 | (ulong)'h' << 32 | (ulong)'i' << 48)), "\"hi\""),
            (Reference("Object", heap.Array(4, tables["__Array<Int32>"], [4, 5])), "int[], 2 elements = {4, 5}"),
            (Reference("Object", node), $"DeviceNode at 0x{node:x} = {{"),
            (Reference("__Array<Object>", heap.Array(8, 0, Wild)), "object[], 2 elements = {null, <damaged: "),

            (Reference("__Array<String>", heap.Array(8, Wild)), $"string[], 1 element = {{<damaged: nothing can be read at 0x{Wild + 8:x}>}}"),
            (Reference("String", heap.Object(0, 0xFFFF_FFFF)), "<damaged: it has the length -1>"),
            (Reference("String", heap.Object(0, 0x7FFF_FFFF)), "<damaged: it has the length 2147483647>"),
            (Reference("String", heap.Object(0, 0x0100_0000)), "<damaged: nothing can be read at "),
            (Reference("__Array<Int32>", heap.Object(0, 0x0100_0000)), "<damaged: nothing can be read at "),
            (Reference(List, heap.Object(tables[List], texts, 5)), "<damaged: it has the length 5>"),
            (Reference(List, heap.Object(tables[List], Wild, 5)), $"<damaged: nothing can be read at 0x{Wild + 8:x}>"),
            (Reference(Dictionary, heap.Object(tables[Dictionary], numbers, entries, 0, 4, 0)), "<damaged: it has the length 4>"),
            (Reference(Dictionary, heap.Object(tables[Dictionary], numbers, 0, 0, 4, 0)), "<damaged: it has no entries>"),
            (Reference("Object", heap.Object(Wild)), "<damaged: it has no known type>"),
        ];
        var output = await Gdb(architecture, program, heap, [.. cases.Select(each => "output " + each.Expression), $"whatis *({List}*)0", $"whatis *({Entry}*)0"]);
        for (var i = 0; i < cases.Length; i++)
            Assert.True(output[i].StartsWith(cases[i].Expected, StringComparison.Ordinal), $"{cases[i].Expression}: expected {cases[i].Expected}, got {output[i]}");
        Assert.Equal("type = List<string>", output[^2].Trim());
        Assert.Equal("type = Entry<ulong, string>", output[^1].Trim());
    }

    /// <summary>A list that holds itself, a long array and a long text end soon.</summary>
    [Fact]
    public async Task WhatIsLongOrGoesInCirclesIsCut()
    {
        var program = RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "x64", "symbols", "shell"));
        var table = (await MethodTables(program, ["__Array<Object>"]))["__Array<Object>"];
        var heap = new Heap();
        var circle = heap.Array(8, table, [0, 0]);
        heap.Write(circle + 16, circle);
        heap.Write(circle + 24, circle);
        var output = await Gdb("x64", program, heap, ["output " + Reference("__Array<Object>", circle), "output " + Reference("__Array<Int32>", heap.Array(4, new ulong[1000])),
            "output " + Reference("String", heap.Text(new string('x', 999) + "y"))]);
        const string inner = "object[], 2 elements = {object[], 2 elements = {...}, object[], 2 elements = {...}}";
        Assert.Equal($"object[], 2 elements = {{{inner}, {inner}}}", output[0].Trim());
        Assert.Equal("int[], 1000 elements = {" + string.Concat(Enumerable.Repeat("0, ", 199)) + "0...}", output[1].Trim());
        Assert.Equal("\"" + new string('x', 200) + "\"...", output[2].Trim());
    }

    private static string Reference(string type, ulong address) => $"*({type}*)0x{address:x}";

    private static string Value(string type, ulong address) => $"*({type}*)0x{address:x}";

    private static string Name => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(each => File.Exists(Path.Combine(each, "gdb-multiarch"))) ? "gdb-multiarch" : "gdb";

    // Where the program's method tables are once it is loaded, by the name of their type.
    private static async Task<Dictionary<string, ulong>> MethodTables(string program, string[] types)
    {
        var gdb = await ExternalProcess.RunAsync(Name, ["-q", "-nx", "-batch", .. types.SelectMany(type => new[] { "-ex", $"info address _ZTV{type.Length}{type}" }), program],
            AppContext.BaseDirectory, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        var found = Regex.Matches(gdb.StandardOutput, "_ZTV[0-9]+(.+)\" is at 0x([0-9a-f]+)");
        Assert.True(found.Count == types.Length, gdb.Transcript);
        return found.ToDictionary(each => each.Groups[1].Value, each => GdbFakeApp.LoadAddress + Convert.ToUInt64(each.Groups[2].Value, 16));
    }

    // What each command printed.
    private static async Task<string[]> Gdb(string architecture, string program, Heap heap, string[] commands)
    {
        var app = new GdbFakeApp(heap.Bytes) { Answer = Status.Ok };
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serving = GdbFakeApp.Serve(listener, app, architecture);
        var script = Path.Combine(RepositoryLayout.RepositoryRoot, "tools", "gdb", "dotos.py");
        var gdb = await ExternalProcess.RunAsync(Name, ["-q", "-nx", "-batch", "-ex", "set pagination off", "-ex", "set confirm off", "-ex", "set auto-connect-native-target off",
            "-ex", "set host-charset UTF-8", "-ex", "source " + script, "-ex", $"target extended-remote 127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", "-ex", "attach 7",
            .. commands.SelectMany(command => new[] { "-ex", "echo \\n====\\n", "-ex", command }), "-ex", "echo \\n====\\n", "-ex", "detach", program],
            AppContext.BaseDirectory, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        await serving.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var parts = gdb.StandardOutput.Split("\n====\n");
        Assert.True(parts.Length == commands.Length + 2 && parts[1].Length != 0, gdb.Transcript);
        Assert.DoesNotContain("Traceback", gdb.Transcript);
        Assert.DoesNotContain("Python Exception", gdb.Transcript);
        return parts[1..^1];
    }

    /// <summary>Objects as the compiler lays them out, from <see cref="GdbFakeApp.Memory"/> on.</summary>
    private sealed class Heap
    {
        private int _used = 0x100;

        public byte[] Bytes { get; } = new byte[0x8000];

        public ulong Text(string text)
        {
            var at = Take(12 + 2 * text.Length + 2);
            BinaryPrimitives.WriteInt32LittleEndian(At(at + 8), text.Length);
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(text.AsSpan()).CopyTo(At(at + 12));
            return at;
        }

        public ulong Words(params ulong[] words)
        {
            var at = Take(8 * words.Length);
            for (var i = 0; i < words.Length; i++)
                Write(at + 8 * (ulong)i, words[i]);
            return at;
        }

        public ulong Object(ulong table, params ulong[] words) => Words([table, .. words, 0, 0, 0, 0, 0, 0, 0, 0]);

        public ulong Array(int size, params ulong[] elements) => Array(size, 0, elements);

        public ulong Array(int size, ulong table, ulong[] elements)
        {
            var at = Take(16 + size * elements.Length);
            Write(at, table);
            Write(at + 8, (ulong)elements.Length);
            Span<byte> word = stackalloc byte[8];
            for (var i = 0; i < elements.Length; i++)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(word, elements[i]);
                word[..size].CopyTo(At(at + 16 + (ulong)(i * size)));
            }

            return at;
        }

        // Value, key, hash code and the next one, as in Dictionary<ulong, string>.
        public ulong Entries(params (ulong Value, ulong Key, int Next)[] entries)
        {
            var at = Words([0, (ulong)entries.Length, .. entries.SelectMany(each => new[] { each.Value, each.Key, (ulong)(uint)each.Next << 32 })]);
            return at;
        }

        public void Write(ulong at, ulong word) => BinaryPrimitives.WriteUInt64LittleEndian(At(at), word);

        private ulong Take(int bytes)
        {
            var at = _used;
            _used += (bytes + 15) & ~15;
            return GdbFakeApp.Memory + (ulong)at;
        }

        private Span<byte> At(ulong address) => Bytes.AsSpan((int)(address - GdbFakeApp.Memory));
    }
}
