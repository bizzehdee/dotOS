using System.Globalization;
using System.Text.RegularExpressions;

namespace DotKernel.Tests.Integration.X64;

/// <summary>An instruction that touches, or may touch, memory below the stack pointer.</summary>
public sealed record RedZoneFinding(string Function, string Instruction, string Reason);

/// <summary>The findings, and the functions read, so a caller can tell an empty result from unparsed input.</summary>
public sealed record RedZoneReport(IReadOnlyList<RedZoneFinding> Findings, IReadOnlyList<string> Functions, int Instructions);

/// <summary>
/// Reads x64 disassembly (llvm-objdump -d, AT&amp;T syntax) and finds code that uses the System V red zone:
/// memory below %rsp, which an interrupt taken in kernel mode would overwrite. It tracks %rsp and %rbp
/// through each function's prologue. Any stack-pointer or frame-pointer use it cannot interpret is reported
/// too, so an unknown code shape fails the check instead of passing it. The one indexed stack access it
/// bounds is RyuJIT's prologue loop that zeroes a large frame's locals (see <c>ZeroInitLoop</c>).
/// </summary>
public static partial class RedZoneChecker
{
    public static RedZoneReport Check(string disassembly)
    {
        var findings = new List<RedZoneFinding>();
        var functions = new List<string>();
        var instructions = 0;
        Frame? frame = null;
        foreach (var rawLine in disassembly.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var header = FunctionHeader().Match(line);
            if (header.Success)
            {
                frame?.Finish(findings);
                frame = new Frame(header.Groups["name"].Value);
                functions.Add(header.Groups["name"].Value);
                continue;
            }

            var instruction = InstructionLine().Match(line);
            if (frame is null || !instruction.Success)
                continue;
            var address = long.Parse(instruction.Groups["address"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var mnemonic = Normalise(instruction.Groups["mnemonic"].Value);
            var operands = Operands(instruction.Groups["operands"].Value);
            frame.Step(address, mnemonic, operands, findings);
            instructions++;
        }

        frame?.Finish(findings);
        return new RedZoneReport(findings, functions, instructions);
    }

    private sealed class Frame(string function)
    {
        // Offsets are from %rsp at the function's entry; the stack grows down, so they are negative.
        private long _rsp;
        private long _lowest;
        private long? _rbp;
        private bool _probedDynamicAllocation;
        private bool _branched;
        private ZeroInitLoop? _loop;

        public void Step(long address, string mnemonic, string operands, List<RedZoneFinding> findings)
        {
            var text = $"{mnemonic} {operands}".Trim();
            if (mnemonic.StartsWith("nop", StringComparison.Ordinal) || mnemonic == "int3")
                return;

            if (_loop is { } loop)
            {
                if (loop.Accept(address, mnemonic, operands, text))
                {
                    if (loop.Complete)
                    {
                        foreach (var store in loop.Stores)
                            CheckStackAccess(store.Text, store.Displacement + loop.LowestIndex, findings);
                        _loop = null;
                    }

                    return;
                }

                Abandon(findings);
            }

            // RyuJIT zeroes a large frame's locals in the prologue, before any branch, with a counter that
            // starts negative and counts up to zero.
            if (!_branched && mnemonic is "mov" or "movabs" && ZeroInitLoop.TryStart(operands) is { } started)
            {
                _loop = started;
                return;
            }

            if (mnemonic.StartsWith('j') || mnemonic is "call" or "ret")
                _branched = true;

            switch (mnemonic)
            {
                case "push":
                    Lower(8);
                    return;
                case "pop":
                    // An epilogue's "pop %rbp" may sit mid-function, with later blocks still on the frame, so
                    // %rbp keeps its frame value; any other write to %rbp clears it below.
                    _rsp += 8;
                    return;
                case "sub" when Immediate(operands, "%rsp") is { } size:
                    Lower(size);
                    return;
                case "add" when Immediate(operands, "%rsp") is { } size:
                    _rsp += size;
                    return;
                case "sub" when RegisterTo(operands, "%rsp"):
                    // A dynamic stackalloc only moves %rsp further down; the static frame still bounds %rbp uses.
                    return;
                case "mov" when operands == "%rsp,%rbp":
                    _rbp = _rsp;
                    return;
                case "lea" when Displaced(operands, "%rsp", "%rbp") is { } offset:
                    _rbp = _rsp + offset;
                    return;
                case "lea" when Displaced(operands, "%rbp", "%rsp") is { } offset && _rbp is { } rbp:
                    _rsp = rbp + offset;
                    return;
                case "test" when operands == "%esp,(%rsp)":
                    // RyuJIT's stack probe touches each page as a large stackalloc moves %rsp down.
                    _probedDynamicAllocation = true;
                    return;
                case "mov" when RegisterTo(operands, "%rsp") && _probedDynamicAllocation:
                    // The end of that probe loop sets %rsp to the probed, lower limit.
                    return;
            }

            var readsOnly = mnemonic is "cmp" or "test";
            if (!readsOnly && (operands.EndsWith(",%rsp", StringComparison.Ordinal) || operands.EndsWith(",%esp", StringComparison.Ordinal)))
            {
                findings.Add(new(function, text, "changes %rsp in a way the check does not recognise"));
                return;
            }

            if (!readsOnly && (operands.EndsWith(",%rbp", StringComparison.Ordinal) || operands.EndsWith(",%ebp", StringComparison.Ordinal)))
                _rbp = null;

            if (mnemonic == "lea")
                return; // computes an address; touches no memory

            foreach (Match memory in MemoryOperand().Matches(operands))
            {
                var access = StackAccess.From(memory);
                if (access is null)
                    continue;
                if (access.Index is not null)
                    findings.Add(new(function, text, "indexes the stack, so the address below %rsp cannot be ruled out"));
                else
                    CheckStackAccess(text, access.Base, access.Displacement, findings);
            }
        }

        public void Finish(List<RedZoneFinding> findings) => Abandon(findings);

        // An unfinished loop shape proves nothing: its stores are reported as unbounded.
        private void Abandon(List<RedZoneFinding> findings)
        {
            if (_loop is null)
                return;
            foreach (var store in _loop.Stores)
                findings.Add(new(function, store.Text, "indexes the stack, so the address below %rsp cannot be ruled out"));
            _loop = null;
        }

        // `lowestDisplacement` is the smallest offset from %rbp the access can reach.
        private void CheckStackAccess(string text, long lowestDisplacement, List<RedZoneFinding> findings) =>
            CheckStackAccess(text, "rbp", lowestDisplacement, findings);

        private void CheckStackAccess(string text, string stackBase, long displacement, List<RedZoneFinding> findings)
        {
            if (stackBase == "rsp" && displacement < 0)
                findings.Add(new(function, text, "addresses memory below %rsp"));
            else if (stackBase == "rbp" && _rbp is null)
                findings.Add(new(function, text, "uses %rbp as a base without a recognised frame-pointer setup"));
            else if (stackBase == "rbp" && _rbp + displacement < _lowest)
                findings.Add(new(function, text, "addresses memory below the frame the prologue allocated"));
        }

        private void Lower(long bytes)
        {
            _rsp -= bytes;
            _lowest = Math.Min(_lowest, _rsp);
        }
    }

    // llvm-objdump writes AT&T mnemonics with an operand-size suffix (pushq, subq, leaq), and a disassembler may
    // mark an alternative encoding with ".s"; the check reasons on the base name.
    private static string Normalise(string mnemonic)
    {
        if (mnemonic.EndsWith(".s", StringComparison.Ordinal))
            mnemonic = mnemonic[..^2];
        foreach (var name in new[] { "push", "pop", "sub", "add", "movabs", "mov", "lea", "test", "cmp", "ret", "call" })
        {
            if (mnemonic.Length == name.Length + 1 && mnemonic.StartsWith(name, StringComparison.Ordinal) && "qlwb".Contains(mnemonic[^1]))
                return name;
        }

        return mnemonic;
    }

    private static string Operands(string raw)
    {
        var withoutComment = raw.Split('#')[0];
        var withoutSymbol = SymbolAnnotation().Replace(withoutComment, "");
        return Whitespace().Replace(withoutSymbol, "");
    }

    private static long? Immediate(string operands, string destination)
    {
        var match = ImmediateTo().Match(operands);
        return match.Success && match.Groups["dest"].Value == destination ? ParseNumber(match.Groups["value"].Value) : null;
    }

    private static bool RegisterTo(string operands, string destination) =>
        RegisterToRegister().Match(operands) is { Success: true } match && match.Groups["dest"].Value == destination;

    private static long? Displaced(string operands, string source, string destination)
    {
        var match = DisplacedTo().Match(operands);
        return match.Success && match.Groups["base"].Value == source && match.Groups["dest"].Value == destination
            ? match.Groups["disp"].Success ? ParseNumber(match.Groups["disp"].Value) : 0
            : null;
    }

    private static long ParseNumber(string text)
    {
        var negative = text.StartsWith('-');
        var digits = negative ? text[1..] : text;
        var value = digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.Parse(digits[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : long.Parse(digits, CultureInfo.InvariantCulture);
        return negative ? -value : value;
    }

    [GeneratedRegex(@"^[0-9a-f]+ <(?<name>.+)>:$")]
    private static partial Regex FunctionHeader();

    [GeneratedRegex(@"^\s*(?<address>[0-9a-f]+):\s+(?<mnemonic>[a-z][a-z0-9.]*)\s*(?<operands>.*)$")]
    private static partial Regex InstructionLine();

    // From the first '<' to the last '>': a generic instantiation's name nests angle brackets
    // ("<Describe<AmdTopology>+0x2c>"), and comments are stripped before this runs.
    [GeneratedRegex(@"<.*>")]
    private static partial Regex SymbolAnnotation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^\$(?<value>-?(0x[0-9a-fA-F]+|\d+)),(?<dest>%\w+)$")]
    private static partial Regex ImmediateTo();

    [GeneratedRegex(@"^%\w+,(?<dest>%\w+)$")]
    private static partial Regex RegisterToRegister();

    [GeneratedRegex(@"^(?<disp>-?(0x[0-9a-fA-F]+|\d+))?\((?<base>%\w+)\),(?<dest>%\w+)$")]
    private static partial Regex DisplacedTo();

    // disp(base,index,scale), each part optional.
    [GeneratedRegex(@"(?<disp>-?(0x[0-9a-fA-F]+|\d+))?\((%(?<base>\w+))?(,(%(?<index>\w+))?(,(?<scale>\d+))?)?\)")]
    private static partial Regex MemoryOperand();

    /// <summary>
    /// A memory operand that involves %rsp or %rbp, as base or as index. With scale 1 the two registers
    /// add the same way, so <see cref="Base"/> is the stack register and <see cref="Index"/> the other one.
    /// </summary>
    private sealed record StackAccess(string Base, string? Index, long Displacement)
    {
        public static StackAccess? From(Match memory)
        {
            var baseRegister = memory.Groups["base"].Success ? memory.Groups["base"].Value : null;
            var index = memory.Groups["index"].Success ? memory.Groups["index"].Value : null;
            var scaled = memory.Groups["scale"].Success && memory.Groups["scale"].Value != "1";
            var displacement = memory.Groups["disp"].Success ? ParseNumber(memory.Groups["disp"].Value) : 0;
            if (IsStack(baseRegister))
                return new(baseRegister!, index, displacement);
            if (IsStack(index))
                // A scaled stack register, or two registers at once: an address the check cannot bound.
                return new(index!, scaled ? "scaled" : baseRegister ?? "none", displacement);
            return null;
        }

        private static bool IsStack(string? register) => register is "rsp" or "rbp";
    }

    /// <summary>
    /// RyuJIT's block zero-initialisation of a large frame (seen in ILC 11.0.0 output):
    /// <code>
    ///     movabsq $-0x60, %rax
    /// L:  movaps  %xmm8, -0x20(%rbp,%rax)
    ///     movaps  %xmm8, -0x10(%rbp,%rax)
    ///     movaps  %xmm8, (%rax,%rbp)
    ///     addq    $0x30, %rax
    ///     jne     L
    /// </code>
    /// The counter starts at -N and rises by K to exactly 0, so inside the loop it is at least -N, and each
    /// store reaches no lower than %rbp + disp - N. Only this exact shape is accepted: stores through the
    /// counter, one add, and a jne back to the first store. Anything else abandons it.
    /// </summary>
    private sealed class ZeroInitLoop
    {
        private readonly string _counter;
        private long _step;
        private long? _firstStore;

        private ZeroInitLoop(string counter, long start)
        {
            _counter = counter;
            LowestIndex = start;
        }

        public long LowestIndex { get; }

        public List<(string Text, long Displacement)> Stores { get; } = [];

        public bool Complete { get; private set; }

        public static ZeroInitLoop? TryStart(string operands)
        {
            var match = ImmediateTo().Match(operands);
            if (!match.Success)
                return null;
            var register = match.Groups["dest"].Value.TrimStart('%');
            var value = ParseNumber(match.Groups["value"].Value);
            return value < 0 && register is not ("rsp" or "rbp") ? new ZeroInitLoop(register, value) : null;
        }

        public bool Accept(long address, string mnemonic, string operands, string text)
        {
            if (_step == 0 && mnemonic is "movaps" or "movups" or "movdqa" or "movdqu" or "mov"
                && MemoryOperand().Match(operands) is { Success: true } memory
                && operands.EndsWith(')')
                && StackAccess.From(memory) is { Base: "rbp" } access
                && access.Index == _counter)
            {
                _firstStore ??= address;
                Stores.Add((text, access.Displacement));
                return true;
            }

            if (_step == 0 && Stores.Count > 0 && mnemonic == "add" && Immediate(operands, "%" + _counter) is { } step && step > 0)
            {
                _step = step;
                return true;
            }

            if (_step > 0 && mnemonic == "jne" && TryParseAddress(operands) == _firstStore && -LowestIndex % _step == 0)
            {
                Complete = true;
                return true;
            }

            return false;
        }

        private static long? TryParseAddress(string operand) =>
            operand.StartsWith("0x", StringComparison.Ordinal)
            && long.TryParse(operand[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }
}
