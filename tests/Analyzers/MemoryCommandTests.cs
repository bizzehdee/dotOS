using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.ShellSubsystem;
using DotOS.User.Runtime;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary><c>memory</c> in the shell (#215): each program's use, and what is left.</summary>
public sealed class MemoryCommandTests
{
    private readonly List<string> _lines = [];

    [Fact]
    public void EachProgramAndWhatIsLeftAreShown()
    {
        new MemoryCommand(new Programs(), _lines.Add).Run();

        Assert.Equal(4, _lines.Count);
        Assert.Equal("shell                   1.5    2.0    1.0   16.0 |    2    3   16 |   10   12  128", _lines[1]);
        Assert.StartsWith("fat32  ", _lines[2]);
        Assert.Equal("left for more programs: 14.5 MiB, 14 threads, 118 capabilities, CPU weight 64", _lines[3]);
    }

    [Fact]
    public void WithoutTheRightItSaysSo()
    {
        new MemoryCommand(new Programs { IsRefused = true }, _lines.Add).Run();
        Assert.Equal("memory failed: status 7", _lines[^1]);

        new MemoryCommand(null, _lines.Add).Run();
        Assert.Equal("memory: not known on this system", _lines[^1]);
    }

    private sealed class Programs : IProcessService
    {
        public bool IsRefused { get; init; }

        public Status Running(uint index, out ulong process, out string name)
        {
            process = index + 1;
            name = index == 0 ? "shell" : index == 1 ? "drivers/fat32/driver.elf" : string.Empty;
            return IsRefused ? Status.MissingRights : index < 2 ? Status.Ok : Status.NotFound;
        }

        public Status Use(ulong process, QuotaPart part, out ulong limit, out ulong used, out ulong peak)
        {
            (used, peak, limit) = part switch
            {
                QuotaPart.Memory => (3UL << 19, 2UL << 20, 16UL << 20),
                QuotaPart.GuaranteedMemory => (1UL << 20, 1UL << 20, 1UL << 20),
                QuotaPart.Threads => (2UL, 3UL, 16UL),
                QuotaPart.Capabilities => (10UL, 12UL, 128UL),
                _ => (64UL, 64UL, 64UL),
            };
            return Status.Ok;
        }

        public Status UsePrograms(MemoryObject programs) => throw new NotSupportedException();

        public Status Prepare(string name, string arguments, ulong memoryBytes, ulong guaranteedBytes, ulong threads, ulong capabilities, ulong cpuWeight, string requiredSubsystem, out ulong spawn) => throw new NotSupportedException();

        public Status CopyPrograms(out MemoryObject programs) => throw new NotSupportedException();

        public Status Grant(ulong spawn, Capability capability, Rights rights) => throw new NotSupportedException();

        public Status Run(ulong spawn, Notification ended, out ulong process) => throw new NotSupportedException();

        public Status ExitStatus(ulong process, out ulong code) => throw new NotSupportedException();

        public Status Kill(ulong process) => throw new NotSupportedException();

        public Status EndAllOf(ulong owner, out uint ended) => throw new NotSupportedException();

        public Status Manifest(string name, out string text) => throw new NotSupportedException();

        public Status ExitRecord(ulong process, out string fault) => throw new NotSupportedException();

        public Status UseLog(Endpoint writer, Endpoint reader) => throw new NotSupportedException();

        public Status UsePrompt(Endpoint console) => throw new NotSupportedException();

        public Status EnableDebugging() => throw new NotSupportedException();

        public Status DebugApp(uint index, out ulong process, out string name) => throw new NotSupportedException();

        public Status DebugOpen(ulong process, out Capability handle, out ulong loadAddress, out ulong heldAt) => throw new NotSupportedException();

        public Status DebugStart(ulong spawn) => throw new NotSupportedException();

        public Status DebugLog(out Endpoint reader) => throw new NotSupportedException();

        public Status DebugClose(ulong process) => throw new NotSupportedException();

        public Status PrepareInstalled(MemoryObject program, string name, string arguments, ulong memoryBytes, ulong guaranteedBytes, ulong threads, ulong capabilities, ulong cpuWeight, string requiredSubsystem, out ulong spawn) => throw new NotSupportedException();
    }
}
