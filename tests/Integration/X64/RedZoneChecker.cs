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
/// too, so an unknown code shape fails the check instead of passing it.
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
                frame = new Frame(header.Groups["name"].Value);
                functions.Add(header.Groups["name"].Value);
                continue;
            }

            var instruction = InstructionLine().Match(line);
            if (frame is null || !instruction.Success)
                continue;
            var mnemonic = Normalise(instruction.Groups["mnemonic"].Value);
            var operands = Operands(instruction.Groups["operands"].Value);
            frame.Step(mnemonic, operands, findings);
            instructions++;
        }

        return new RedZoneReport(findings, functions, instructions);
    }

    private sealed class Frame(string function)
    {
        // Offsets are from %rsp at the function's entry; the stack grows down, so they are negative.
        private long _rsp;
        private long _lowest;
        private long? _rbp;
        private bool _probedDynamicAllocation;

        public void Step(string mnemonic, string operands, List<RedZoneFinding> findings)
        {
            var text = $"{mnemonic} {operands}".Trim();
            if (mnemonic.StartsWith("nop", StringComparison.Ordinal) || mnemonic == "int3")
                return;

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

            foreach (Match memory in StackOperand().Matches(operands))
            {
                var displacement = memory.Groups["disp"].Success ? ParseNumber(memory.Groups["disp"].Value) : 0;
                if (memory.Groups["index"].Success)
                    findings.Add(new(function, text, "indexes the stack, so the address below %rsp cannot be ruled out"));
                else if (memory.Groups["base"].Value == "rsp" && displacement < 0)
                    findings.Add(new(function, text, "addresses memory below %rsp"));
                else if (memory.Groups["base"].Value == "rbp" && _rbp is null)
                    findings.Add(new(function, text, "uses %rbp as a base without a recognised frame-pointer setup"));
                else if (memory.Groups["base"].Value == "rbp" && _rbp + displacement < _lowest)
                    findings.Add(new(function, text, "addresses memory below the frame the prologue allocated"));
            }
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
        foreach (var name in new[] { "push", "pop", "sub", "add", "mov", "lea", "test", "cmp", "ret", "call" })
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

    [GeneratedRegex(@"^\s*[0-9a-f]+:\s+(?<mnemonic>[a-z][a-z0-9.]*)\s*(?<operands>.*)$")]
    private static partial Regex InstructionLine();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex SymbolAnnotation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^\$(?<value>-?(0x[0-9a-fA-F]+|\d+)),(?<dest>%\w+)$")]
    private static partial Regex ImmediateTo();

    [GeneratedRegex(@"^%\w+,(?<dest>%\w+)$")]
    private static partial Regex RegisterToRegister();

    [GeneratedRegex(@"^(?<disp>-?(0x[0-9a-fA-F]+|\d+))?\((?<base>%\w+)\),(?<dest>%\w+)$")]
    private static partial Regex DisplacedTo();

    [GeneratedRegex(@"(?<disp>-?(0x[0-9a-fA-F]+|\d+))?\(%(?<base>rsp|rbp)(?<index>,%\w+(,\d+)?)?\)")]
    private static partial Regex StackOperand();
}
