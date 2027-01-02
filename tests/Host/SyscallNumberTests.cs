using DotOS.Abi;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// Syscall numbers are permanent (plan §21, decided 2026-12-17): once assigned, a number never changes and is never
/// reused, and a new call takes the next number after the highest ever assigned. This pins every number assigned so
/// far. When a call is added, add it to <see cref="Assigned"/> too, with the number it was given; never edit a line.
/// </summary>
public sealed class SyscallNumberTests
{
    // Every number ever assigned, as it was assigned. Append only.
    private static readonly (string Name, ulong Number)[] Assigned =
    [
        ("DebugPrint", 1), ("DebugBreak", 2), ("ThreadExit", 3), ("Yield", 4), ("Sleep", 5),
        ("CapDuplicate", 10), ("CapClose", 11), ("CapRevoke", 12), ("CapInfo", 13),
        ("Call", 20), ("Reply", 21), ("ReplyRecv", 22), ("Send", 23), ("Recv", 24), ("NotifySignal", 25), ("NotifyWait", 26),
        ("MemCreate", 30), ("MemMap", 31), ("MemUnmap", 32), ("MemProtect", 33), ("MemClone", 34), ("PagerBind", 35),
        ("ProcessCreate", 40), ("ThreadCreate", 41), ("ThreadStart", 42), ("ThreadSuspend", 43), ("ThreadResume", 44),
        ("ThreadGetState", 45), ("ThreadSetState", 46),
        ("FutexWait", 50), ("FutexWake", 51),
        ("ExceptionPortBind", 55), ("ExceptionReply", 56),
        ("IrqBind", 60), ("IrqAck", 61), ("IoPortGrant", 62), ("MmioMap", 63), ("DmaAlloc", 64), ("DmaSync", 65), ("MsiConfigure", 66),
        ("EndpointCreate", 67), ("IpcBufferSet", 68), ("NotificationCreate", 69),
        ("CapGrant", 70), ("ProcessExitStatus", 71), ("QuotaGet", 72),
        ("ProcessExit", 73), ("RandomGet", 74), ("HardwareCreate", 75), ("ClockGet", 76), ("ProcessKill", 77), ("EndpointShut", 78), ("KernelLogRead", 79), ("ProcessExitRecord", 80), ("ProcessSetName", 81), ("ProcessThread", 82), ("ProcessRead", 83), ("SerialRead", 84), ("SerialWrite", 85), ("FirmwareRegionAccess", 86), ("FirmwareEvent", 87), ("MachineStop", 88), ("MachineCpu", 89),
        ("MachinePower", 90), ("CpuCount", 91), ("ProcessWrite", 92), ("ThreadStep", 93),
    ];

    private static IEnumerable<(string Name, ulong Number)> Calls =>
        // By name: a call that got Count's number would be passed over as Count.
        Enum.GetNames<SyscallNumber>()
            .Where(n => n is not (nameof(SyscallNumber.None) or nameof(SyscallNumber.Count)))
            .Select(n => (n, (ulong)Enum.Parse<SyscallNumber>(n)));

    [Fact]
    public void EveryAssignedNumberKeepsItsCall()
    {
        foreach (var (name, number) in Assigned)
        {
            Assert.True(Enum.TryParse<SyscallNumber>(name, out var call), $"{name} ({number}) was removed: a withdrawn call keeps its number.");
            Assert.True((ulong)call == number, $"{name} moved from {number} to {(ulong)call}: assigned numbers never change.");
        }
    }

    [Fact]
    public void NewCallsTakeNumbersAfterTheHighestEverAssigned()
    {
        var highest = Assigned.Max(a => a.Number);
        var known = Assigned.Select(a => a.Name).ToHashSet();
        foreach (var (name, number) in Calls.Where(c => !known.Contains(c.Name)))
            Assert.True(number > highest, $"{name} has {number}: a new call takes a number after {highest}, never one in a gap.");
    }

    [Fact]
    public void NoNumberIsUsedTwiceAndCountIsAboveThemAll()
    {
        var numbers = Calls.Select(c => c.Number).ToList();
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
        Assert.Equal(0UL, (ulong)SyscallNumber.None);
        Assert.Equal((ulong)SyscallNumber.Count, numbers.Max() + 1);
    }
}
