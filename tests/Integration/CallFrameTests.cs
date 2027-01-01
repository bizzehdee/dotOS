using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using DotOS.User.Runtime.Exceptions;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The user runtime's reader for call frames and exception clauses (#120), on the programs that were built: every method is found, every handler is one, and from every address where
/// something changes the way to the caller is the one that LLVM reads from the same data.
/// </summary>
public sealed partial class CallFrameTests
{
    private const ulong Stack = 0x4000;             // of the made-up stack, which begins where it lies in this process
    private const int StackBytes = 0x1_0000;
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public void EveryMethodAndHandlerOfEveryProgramIsFound(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var programs = 0;
        foreach (var path in Directory.GetFiles(ProgramDirectory(arch)))
        {
            using var image = LoadedImage.TryLoad(path);
            if (image == null)
                continue;
            programs++;
            Assert.True(image.Frames.Count > 100, $"{path}: {image.Frames.Count} methods");
            for (uint i = 0; i < image.Frames.Count; i++)
            {
                Assert.True(image.Frames.TryFind(image.Frames.StartOf(i), out var method), $"{path}: method {i}");
                Assert.True(image.Frames.TryFind(method.End - 1, out var same) && same.Start == method.Start, $"{path}: the end of method {i}");
                var clauses = MethodClauses.Of(method);
                while (clauses.TryNext(out var clause))
                {
                    Assert.True(clause.TryStart <= clause.TryEnd && image.Frames.TryFind(clause.TryStart, out _), $"{path}: a try of method {i}");
                    Assert.True(image.Frames.TryFind(clause.Handler, out var handler) && handler.Start == clause.Handler, $"{path}: a handler of method {i}");
                    Assert.True(clause.Kind != ClauseKind.Filter || (image.Frames.TryFind(clause.Filter, out var filter) && filter.Start == clause.Filter), $"{path}: a filter of method {i}");
                }
            }
        }

        Assert.True(programs > 20, $"{programs} programs");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheWayToTheCallerIsTheOneThatLlvmReads(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var path = Path.Combine(ProgramDirectory(arch), "kernel-tests");
        var result = await ExternalProcess.RunAsync("llvm-dwarfdump", ["--eh-frame", path], RepositoryLayout.RepositoryRoot, ToolTimeout, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.Transcript);
        using var image = LoadedImage.TryLoad(path);
        Assert.NotNull(image);

        var rows = 0;
        foreach (var line in result.StandardOutput.Split('\n'))
        {
            var row = RowLine().Match(line);
            if (!row.Success || line.Contains("undefined", StringComparison.Ordinal))
                continue;
            rows++;
            CheckRow(arch, image, ulong.Parse(row.Groups["at"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), row, line);
        }

        Assert.True(rows > 1000, $"{rows} rows");
    }

    private static unsafe void CheckRow(string arch, LoadedImage image, ulong at, Match row, string line)
    {
        var stack = (byte*)NativeMemory.AlignedAlloc(StackBytes, 16);
        try
        {
            for (var i = 0; i < StackBytes / 8; i++)
                ((ulong*)stack)[i] = 0x1000_0000UL + (ulong)i;
            var before = default(FrameRegisters);
            for (var i = 0; i < FrameRegisters.Count; i++)
                before.Values[i] = 0x2000_0000UL + (ulong)i;
            var frameRegister = Number(arch, row.Groups["register"].Value);
            before.Values[frameRegister] = (ulong)stack + Stack;
            before.Pc = image.Address(at) + 1;
            var frameAddress = (ulong)stack + Stack + (row.Groups["offset"].Success ? ulong.Parse(row.Groups["offset"].Value, CultureInfo.InvariantCulture) : 0);

            Assert.True(image.Frames.TryFind(before.Pc - 1, out var method), line);
            var after = before;
            Assert.True(image.Frames.TryUnwind(method, ref after, (ulong)stack, (ulong)stack + StackBytes, &Unsigned), line);

            var expected = before;
            var returnColumn = arch == "x64" ? 16 : arch == "arm64" ? 30 : 1;
            foreach (Match saved in SavedRegister().Matches(row.Groups["rest"].Value))
            {
                var value = *(ulong*)(frameAddress - ulong.Parse(saved.Groups["offset"].Value, CultureInfo.InvariantCulture));
                expected.Values[Number(arch, saved.Groups["register"].Value)] = value;
            }

            Assert.Equal(expected.Values[returnColumn], after.Pc);
            expected.Values[arch == "x64" ? 7 : arch == "arm64" ? 31 : 2] = frameAddress;
            for (var i = 0; i < FrameRegisters.Count; i++)
            {
                if (arch != "x64" || i != returnColumn)
                    Assert.True(expected.Values[i] == after.Values[i], $"{line}: register {i} is 0x{after.Values[i]:x}, and should be 0x{expected.Values[i]:x}");
            }
        }
        finally
        {
            NativeMemory.AlignedFree(stack);
        }
    }

    private static ulong Unsigned(ulong returnAddress, ulong stackPointer) => returnAddress;

    // DWARF's number of a register with LLVM's name.
    private static int Number(string arch, string name) => name switch
    {
        "RBX" => 3,
        "RBP" => 6,
        "RSP" => 7,
        "RIP" => 16,
        "WSP" or "SP" => 31,
        "LR" => 30,
        "FP" => 29,
        _ when name[0] == 'F' => 32 + int.Parse(name.AsSpan(1, name.IndexOf('_', StringComparison.Ordinal) - 1), CultureInfo.InvariantCulture),
        _ when name[0] is 'B' or 'D' => 64 + int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture),
        _ when name[0] is 'R' or 'W' or 'X' => int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"{arch} has no register {name}", nameof(name)),
    };

    private static string ProgramDirectory(string arch) => Path.Combine(Path.GetDirectoryName(RepositoryLayout.KernelImage(arch))!, "user");

    [GeneratedRegex(@"^\s+0x(?<at>[0-9a-f]+): CFA=(?<register>[A-Z0-9_]+)(\+(?<offset>\d+))?(: (?<rest>.*))?$")]
    private static partial Regex RowLine();

    [GeneratedRegex(@"(?<register>[A-Z0-9_]+)=\[CFA-(?<offset>\d+)\]")]
    private static partial Regex SavedRegister();

    /// <summary>A program, laid out in memory as the loader does it, but without relocations, which none of this data needs.</summary>
    private sealed unsafe class LoadedImage : IDisposable
    {
        private const uint ProgramLoad = 1;
        private const uint ProgramExceptionFrames = 0x6474_E550;

        private readonly byte* _memory;
        private CallFrames _frames;

        private LoadedImage(byte[] file, ulong bytes)
        {
            _memory = (byte*)NativeMemory.AlignedAlloc((nuint)bytes, 4096);
            new Span<byte>(_memory, checked((int)bytes)).Clear();
            foreach (var (type, offset, address, fileBytes, _) in Programs(file))
            {
                if (type == ProgramLoad)
                    file.AsSpan((int)offset, (int)fileBytes).CopyTo(new Span<byte>(_memory + address, (int)fileBytes));
            }
        }

        public ref readonly CallFrames Frames => ref _frames;

        public ulong Address(ulong linked) => (ulong)_memory + linked;

        public static LoadedImage? TryLoad(string path)
        {
            var file = File.ReadAllBytes(path);
            if (file.Length < 64 || BinaryPrimitives.ReadUInt32BigEndian(file) != 0x7F45_4C46)
                return null;
            var programs = Programs(file).ToList();
            var image = new LoadedImage(file, programs.Where(program => program.Type == ProgramLoad).Max(program => program.Address + program.Bytes));
            var index = Assert.Single(programs, program => program.Type == ProgramExceptionFrames);
            Assert.True(image._frames.Initialise(image._memory + index.Address, index.Bytes, BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(18))), path);
            return image;
        }

        public void Dispose() => NativeMemory.AlignedFree(_memory);

        private static IEnumerable<(uint Type, ulong Offset, ulong Address, ulong FileBytes, ulong Bytes)> Programs(byte[] file)
        {
            var at = (int)BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(32));
            for (int i = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(56)); i != 0; i--, at += 56)
            {
                yield return (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at)), Word(file, at + 8), Word(file, at + 16), Word(file, at + 32), Word(file, at + 40));
            }
        }

        private static ulong Word(byte[] file, int at) => BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(at));
    }
}
