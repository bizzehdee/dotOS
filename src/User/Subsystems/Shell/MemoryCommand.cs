#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.ShellSubsystem
{
    /// <summary>What each program uses of its quota, and what is left for more of them (#215). Tested on the host.</summary>
    internal sealed class MemoryCommand
    {
        private const uint MaxListed = 256;
        private const int NameWidth = 20;
        private const int MemoryWidth = 7;
        private const int CountWidth = 5;
        private const string DriverPrefix = "drivers/";
        private const string DriverSuffix = "/driver.elf";

        private readonly IProcessService? _processes;
        private readonly Action<string> _writeLine;

        /// <param name="processes">Null when the shell was given none.</param>
        public MemoryCommand(IProcessService? processes, Action<string> writeLine)
        {
            _processes = processes;
            _writeLine = writeLine;
        }

        public void Run()
        {
            if (_processes == null)
            {
                _writeLine("memory: not known on this system");
                return;
            }

            _writeLine("program              memory in MiB: now, most, set aside, limit | threads: now, most, given | capabilities: now, most, given");
            for (uint i = 0; i < MaxListed; i++)
            {
                var status = _processes.Running(i, out var process, out var name);
                if (status == Status.NotFound)
                    break;
                if (status != Status.Ok)
                {
                    _writeLine("memory failed: status " + ((ulong)status).ToString());
                    return;
                }

                // One that ends meanwhile is left out.
                if (_processes.Use(process, QuotaPart.Memory, out var limit, out var used, out var peak) == Status.Ok
                    && _processes.Use(process, QuotaPart.GuaranteedMemory, out var guaranteed, out _, out _) == Status.Ok && Counts(process, QuotaPart.Threads) is { } threads && Counts(process, QuotaPart.Capabilities) is { } capabilities)
                    _writeLine(Short(name).PadRight(NameWidth) + Mebibytes(used).PadLeft(MemoryWidth) + Mebibytes(peak).PadLeft(MemoryWidth) + Mebibytes(guaranteed).PadLeft(MemoryWidth) + Mebibytes(limit).PadLeft(MemoryWidth)
                        + " |" + threads + " |" + capabilities);
            }

            if (Left(QuotaPart.Memory) is { } memory && Left(QuotaPart.Threads) is { } moreThreads && Left(QuotaPart.Capabilities) is { } moreCapabilities
                && _processes.Use(IProcessService.Pool, QuotaPart.CpuWeight, out var weight, out _, out _) == Status.Ok)
                _writeLine("left for more programs: " + Mebibytes(memory) + " MiB, " + moreThreads.ToString() + " threads, " + moreCapabilities.ToString() + " capabilities, CPU weight " + weight.ToString());
        }

        private string? Counts(ulong process, QuotaPart part) =>
            _processes!.Use(process, part, out var limit, out var used, out var peak) == Status.Ok
                ? used.ToString().PadLeft(CountWidth) + peak.ToString().PadLeft(CountWidth) + limit.ToString().PadLeft(CountWidth)
                : null;

        private ulong? Left(QuotaPart part) => _processes!.Use(IProcessService.Pool, part, out var limit, out var used, out _) == Status.Ok ? limit - used : null;

        // A driver is called what the drv commands call it.
        private static string Short(string name) =>
            name.StartsWith(DriverPrefix, StringComparison.Ordinal) && name.EndsWith(DriverSuffix, StringComparison.Ordinal)
                ? name.Substring(DriverPrefix.Length, name.Length - DriverPrefix.Length - DriverSuffix.Length)
                : name;

        private static string Mebibytes(ulong bytes) => (bytes >> 20).ToString() + "." + (((bytes & 0xFFFFF) * 10) >> 20).ToString();
    }
}
