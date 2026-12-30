using System.Globalization;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The memory budget (#215): with the desktop up on a machine with 1 GiB there is room for eight apps with the usual quota. When this fails, something took more than it
/// did, and <c>memory</c> shows what.
/// </summary>
public sealed partial class MemoryTests
{
    private const double LeastMebibytes = 128;
    private const int LeastThreads = 128;
    private const int LeastCapabilities = 512;
    private const int LeastCpuWeight = 256;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThereIsRoomForAppsBesidesTheDesktop(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: is there");
        await shell.SeeAsync("user device: the drivers on the disk are known");
        await shell.AskAsync("memory", "left for more programs: .*");

        var left = Left().Match(person.Qemu.OutputSoFar);
        Assert.True(left.Success, person.Qemu.OutputSoFar);
        TestContext.Current.TestOutputHelper?.WriteLine($"{arch}: {left.Value}");
        Assert.True(double.Parse(left.Groups[1].Value, CultureInfo.InvariantCulture) >= LeastMebibytes && Count(2) >= LeastThreads && Count(3) >= LeastCapabilities && Count(4) >= LeastCpuWeight,
            $"{arch}: too little is left for apps.\n{person.Qemu.OutputSoFar}");

        int Count(int group) => int.Parse(left.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("left for more programs: ([0-9.]+) MiB, ([0-9]+) threads, ([0-9]+) capabilities, CPU weight ([0-9]+)")]
    private static partial Regex Left();
}
