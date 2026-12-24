using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using DotKernel.AcpiSubsystem.Aml;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// ACPICA's own test suite (aslts) on the interpreter (#62), against what ACPICA's interpreter gives for the same tables.
/// Opt-in: <c>build/aml-conformance.sh</c> compiles the suite, which is not in the repository, and records ACPICA's results;
/// <c>DK_AML_CONFORMANCE</c> names the directory it made.
/// </summary>
public sealed partial class AmlConformanceTests
{
    private const string DirectoryVariable = "DK_AML_CONFORMANCE";
    private const int StackBytes = 256 * 1024 * 1024;     // this runtime's frames are larger than the target's

    // Results that differ on purpose, or that a test machine without devices cannot give, as <collection>:<case>:<test>.
    private static readonly Dictionary<string, string> s_differences = new()
    {
        ["bdemo:Demo of bug 85:me3a"] = "the same error under another name: the local was never set",
        ["bdemo:Demo of bug 241:m129"] = "ACPICA goes on inside the failed term and counts a second error",
        ["exceptions:exc_ref:m106"] = "ACPICA refuses RefOf(DerefOf(x)) of a plain value; here it refers to x",
        ["complex:misc:m15b-1"] = Lenient,
        ["complex:misc:m15b-2"] = Lenient,
        ["exceptions:exc_result2:RES5-m689-m020-NL"] = Lenient,
        ["exceptions:exc_result2:RES5-m689-m020-LL"] = Lenient,
        ["exceptions:exc_result2:RES5-m689-m020-LP"] = Lenient,
        ["exceptions:exc_result2:RES5-m689-m020-NA-REF"] = Lenient,
        ["bdemo:Demo of bug 217:m036"] = NoConnect,
        ["functional:region:m7f1"] = NoConnect,
        ["functional:region:m71f"] = NoDevice,
        ["functional:region:m740"] = NoDevice,
        ["functional:region:m746"] = NoDevice,
        ["functional:region:m768"] = NoDevice,
        ["functional:table:TLT0.tste"] = "it loads a table that only acpiexec has",
        ["functional:constant:EXT1"] = "it reads PCI configuration space for no device, which acpiexec answers",
        ["functional:synchronization:EVN0"] = "it waits for longer than AmlLimits.EvaluationNanoseconds",
    };

    private const string Lenient = "Store takes an object without a value, such as a device; ACPICA does with interpreter slack only, which Linux turns on";
    private const string NoConnect = "_REG is not run for a region a method makes in memory, which is always there";
    private const string NoDevice = "it needs the serial bus or platform channel that acpiexec imitates";

    [Fact]
    public void WhatPassesOnAcpicaPassesHereButForKnownDifferences()
    {
        var directory = Environment.GetEnvironmentVariable(DirectoryVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(directory), $"{DirectoryVariable} is not set");
        var tables = Directory.GetFiles(directory!, "*.aml").Order(StringComparer.Ordinal).ToList();
        var reports = new List<string>[tables.Count];
        var compared = 0;
        Parallel.For(0, tables.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            reports[i] = Compare(tables[i], out var checks);
            Interlocked.Add(ref compared, checks);
        });
        var all = reports.SelectMany(report => report).ToList();
        var differences = all.Where(line => !s_differences.Keys.Any(known => line.Contains($": {known} (", StringComparison.Ordinal))).ToList();
        differences.AddRange(s_differences.Keys.Where(known => !all.Any(line => line.Contains($": {known} (", StringComparison.Ordinal)))
            .Select(known => $"{known} is listed as different, but is not"));
        File.WriteAllLines(Path.Combine(directory!, "report.txt"), [$"{compared} compared, {all.Count} different, {differences.Count} of them unexpected", .. differences]);
        Assert.NotEqual(0, compared);
        Assert.True(differences.Count == 0, $"{differences.Count} of {compared}:\n{string.Join('\n', differences.Take(100))}");
    }

    // Each result ACPICA's interpreter passed that is not a pass here.
    private static List<string> Compare(string table, out int compared)
    {
        var name = Path.GetFileNameWithoutExtension(table);
        var expected = Passes(File.ReadAllLines(Path.ChangeExtension(table, ".txt"))
            .Select(line => AcpicaLine().Match(line)).Where(match => match.Success).Select(match => match.Groups[1].Value));
        compared = expected.Values.Sum();
        if (compared == 0)
            return [];
        var data = File.ReadAllBytes(table);
        var host = new Host(Split(data));
        var end = "did not run";
        var runner = new Thread(() => end = Run(host), StackBytes);
        runner.Start();
        runner.Join();
        File.WriteAllLines(Path.ChangeExtension(table, ".ours"), [.. host.Problems, .. host.Output, end]);
        var passes = Passes(host.Output);
        return [.. expected.Where(result => passes.GetValueOrDefault(result.Key) < result.Value).Select(result => $"{name}: {result.Key} ({end})")];
    }

    private static string Run(Host host)
    {
        try
        {
            var interpreter = new AmlInterpreter(host);
            // As acpiexec: the suite's _ERR notes the error, and the method goes on.
            interpreter.GoesOnAfter = (error, where) =>
            {
                host.Output.Add($"error: {error} {where}");
                var (code, name) = Acpica(error);
                return interpreter.Evaluate(@"\_ERR", new AmlInteger(code), new AmlString(name), AmlInteger.Zero).Error == AmlError.None;
            };
            foreach (var table in host.Tables)
            {
                var loaded = interpreter.Load(table);
                if (loaded.Error != AmlError.None)
                    return $"load: {loaded.Error} {loaded.Where}";
            }

            interpreter.Initialize();
            var result = interpreter.Evaluate(@"\MAIN");
            return $"{result.Error} {result.Where}";
        }
        catch (Exception e)
        {
            return $"threw {e}";
        }
    }

    // A module's file can hold several tables. The DSDT is loaded first.
    private static List<byte[]> Split(byte[] file)
    {
        var tables = new List<byte[]>();
        for (var at = 0; at < file.Length; at += tables[^1].Length)
            tables.Add(file.AsSpan(at, (int)AmlTables.ReadUInt32(file, at + AmlTables.LengthOffset)).ToArray());
        return [.. tables.OrderBy(table => AmlTables.Text(table, 0, 4) == "DSDT" ? 0 : 1)];
    }

    // The ":CTST:<collection>:<case>:<test>:PASS:" lines, which each test gives at its end, and how often: some run more than once.
    private static Dictionary<string, int> Passes(IEnumerable<string> output) =>
        output.Where(line => line.StartsWith(":CTST:", StringComparison.Ordinal) && line.EndsWith(":PASS:", StringComparison.Ordinal))
            .GroupBy(line => line[6..^6]).ToDictionary(lines => lines.Key, lines => lines.Count());

    // ACPICA's code and name for an error (acexcep.h).
    private static (ulong Code, string Name) Acpica(AmlError error) => error switch
    {
        AmlError.NotFound => (0x05, "AE_NOT_FOUND"),
        AmlError.AlreadyExists => (0x07, "AE_ALREADY_EXISTS"),
        AmlError.TooLarge => (0x10, "AE_LIMIT"),
        AmlError.BadTable => (0x2001, "AE_BAD_SIGNATURE"),
        AmlError.BadOpcode => (0x3001, "AE_AML_BAD_OPCODE"),
        AmlError.OperandType => (0x3003, "AE_AML_OPERAND_TYPE"),
        AmlError.OperandValue => (0x3004, "AE_AML_OPERAND_VALUE"),
        AmlError.Uninitialized => (0x3005, "AE_AML_UNINITIALIZED_LOCAL"),
        AmlError.UninitializedElement => (0x3007, "AE_AML_UNINITIALIZED_ELEMENT"),
        AmlError.NumericOverflow => (0x3008, "AE_AML_NUMERIC_OVERFLOW"),
        AmlError.RegionLimit => (0x3009, "AE_AML_REGION_LIMIT"),
        AmlError.BufferLimit => (0x300A, "AE_AML_BUFFER_LIMIT"),
        AmlError.PackageLimit => (0x300B, "AE_AML_PACKAGE_LIMIT"),
        AmlError.DivideByZero => (0x300C, "AE_AML_DIVIDE_BY_ZERO"),
        AmlError.BadName => (0x300D, "AE_AML_BAD_NAME"),
        AmlError.StringLimit => (0x3011, "AE_AML_STRING_LIMIT"),
        AmlError.CallDepth => (0x3013, "AE_AML_METHOD_LIMIT"),
        AmlError.NotOwner => (0x3014, "AE_AML_NOT_OWNER"),
        AmlError.MutexOrder => (0x3015, "AE_AML_MUTEX_ORDER"),
        AmlError.MutexNotAcquired => (0x3016, "AE_AML_MUTEX_NOT_ACQUIRED"),
        AmlError.RegisterLimit => (0x3019, "AE_AML_REGISTER_LIMIT"),
        AmlError.NoEndTag => (0x301C, "AE_AML_NO_RESOURCE_END_TAG"),
        AmlError.LoopTimeout => (0x3021, "AE_AML_LOOP_TIMEOUT"),
        AmlError.TargetType => (0x3023, "AE_AML_TARGET_TYPE"),
        _ => (0x01, "AE_ERROR"),
    };

    [GeneratedRegex("""^ACPI Debug:\s+"(.*)"$""")]
    private static partial Regex AcpicaLine();

    /// <summary>acpiexec's machine: every region is memory of its own that starts as zeros. Sleeping takes no time but counts.</summary>
    private sealed class Host(List<byte[]> tables) : IAmlHost
    {
        private const ulong StallOverhead = 50_000;       // of usleep, which acpiexec stalls with and a test counts on

        // Tables acpiexec has and tests look for. They read no more than the header.
        private static readonly string[] s_acpiexecTables = ["DSDT", "FACP", "TEST", "BAD!", "OEM1"];

        private readonly Dictionary<(AmlSpace, ulong), byte> _memory = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private ulong _slept;

        public List<byte[]> Tables { get; } = tables;

        public List<string> Output { get; } = [];

        public List<string> Problems { get; } = [];

        public ulong Nanoseconds => (ulong)_clock.Elapsed.TotalNanoseconds + _slept;

        public void Enter()
        {
        }

        public void Leave()
        {
        }

        public bool TryTakeLock() => true;

        public void GiveLock()
        {
        }

        public void Sleep(uint milliseconds) => _slept += milliseconds * 1_000_000UL;

        public void Stall(uint microseconds) => _slept += microseconds * 1_000UL + StallOverhead;

        public AmlError AccessRegion(AmlRegion region, ulong address, int bytes, bool write, ref ulong value)
        {
            if (!write)
                value = 0;
            for (var i = 0; i < bytes; i++)
            {
                var key = (region.Space, address + (ulong)i);
                if (write)
                    _memory[key] = (byte)(value >> (8 * i));
                else
                    value |= (ulong)_memory.GetValueOrDefault(key) << (8 * i);
            }

            return AmlError.None;
        }

        public byte[]? FindTable(string signature, string oemId, string oemTableId) =>
            Tables.FirstOrDefault(table => AmlTables.Text(table, 0, 4) == signature)
            ?? (signature == "SSDT" ? ExpectedSsdt() : s_acpiexecTables.Contains(signature) ? Header(signature) : null);

        private static byte[] Header(string signature, int length = AmlTables.HeaderBytes)
        {
            var table = new byte[length];
            Encoding.ASCII.GetBytes(signature, table);
            table[AmlTables.LengthOffset] = (byte)length;
            table[8] = 2;           // the revision, for 64-bit integers
            return table;
        }

        // acpiexec has an SSDT of its own. The tests that read it hold a copy to compare with.
        private byte[] ExpectedSsdt()
        {
            ReadOnlySpan<byte> start = [.. "SSDT"u8, 0x3E, 0, 0, 0];
            var at = Tables[0].AsSpan(AmlTables.HeaderBytes).IndexOf(start);
            return at < 0 ? Header("SSDT", start[4]) : Tables[0].AsSpan(AmlTables.HeaderBytes + at, start[4]).ToArray();
        }

        public void Notify(AmlNode node, ulong value)
        {
        }

        public void Fatal(byte type, uint code, ulong argument)
        {
        }

        public void DebugOutput(string text) => Output.Add(text.Trim('"'));

        public void LoadProblem(AmlError error, string where) => Problems.Add($"{error} {where}");
    }
}
