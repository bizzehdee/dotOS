using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Names and the time from the network (#89), as a person at the shell sees them, on a network that the test plays: a server for names, and a time
/// server whose clock is two hours ahead of this machine's.
/// </summary>
public sealed class NamesAndTimeTests
{
    private const string Known = "host.example";
    private const string Address = "10.0.11.9";
    private static readonly TimeSpan Ahead = TimeSpan.FromHours(2);
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheNetworksServersAreUsed(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var asked = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var network = new PlayedNetwork((server, port, message) =>
        {
            asked.Add($"{server}:{port}");
            return (server, port) switch
            {
                (PlayedNetwork.Names, 53) => Resolve(message),
                (PlayedNetwork.Time, 123) => TellTime(message),
                _ => null,
            };
        });
        await using var qemu = Qemu.StartTestImage(arch, qemuArguments: [.. network.Arguments, "-device", "virtio-net-pci-non-transitional,netdev=net0"], scenario: "shell", interactive: true);
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user time: holds endpoint\\(receive\\) endpoint\\(send\\) endpoint\\(send\\)");
        await shell.SeeAsync("user time: the time is from the network");
        await shell.AskAsync("net", "names from 10\\.0\\.11\\.3");
        await shell.AskAsync("net", "the time from 10\\.0\\.11\\.4");
        // The name needs the internet, and its address is one nearby.
        await qemu.WriteInputAsync($"ping {Known}\r");
        await shell.AnswerAsync("May the app ping talk to the internet", "y");
        await shell.AnswerAsync("May the app ping talk to the local network", "y");
        await shell.AskAsync($"ping {Known}", "4 of 4 answered", 30);
        Assert.True(await qemu.WaitForLinesAsync($"(dk> )?{Regex.Escape(Known)} is {Regex.Escape(Address)}", 1, StepTimeout, cancellation), qemu.OutputSoFar);
        await shell.AskAsync("ping other.example", "(dk> )?other\\.example has no address");
        await shell.AskAsync("time", "(dk> )?20.* UTC \\(from the network\\)");

        var shown = DateTime.ParseExact(Regex.Matches(qemu.OutputSoFar, "(20[0-9-]+ [0-9:]+) UTC \\(from the network\\)")[^1].Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        Assert.InRange((shown - DateTime.UtcNow - Ahead).TotalSeconds, -30, 5);
        // Nobody else was asked anything.
        Assert.Equal([$"{PlayedNetwork.Names}:53", $"{PlayedNetwork.Time}:123"], asked.Distinct().Order());
        Assert.False(network.Played.IsFaulted, network.Played.Exception?.ToString());
    }

    // One name has an IPv4 address; no other is there.
    private static byte[] Resolve(byte[] question)
    {
        var name = new StringBuilder();
        var at = 12;
        for (; question[at] != 0; at += question[at] + 1)
            name.Append(name.Length == 0 ? "" : ".").Append(Encoding.ASCII.GetString(question, at + 1, question[at]));
        var isKnown = name.ToString() == Known;
        var hasAddress = isKnown && question[at + 2] == 1;
        byte[] answer = [.. question];
        (answer[2], answer[3], answer[7]) = (0x81, (byte)(isKnown ? 0x80 : 0x83), (byte)(hasAddress ? 1 : 0));
        return hasAddress ? [.. answer, 0xC0, 12, 0, 1, 0, 1, 0, 0, 1, 0, 0, 4, .. System.Net.IPAddress.Parse(Address).GetAddressBytes()] : answer;
    }

    private static byte[] TellTime(byte[] question)
    {
        var since1900 = DateTime.UtcNow + Ahead - new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var stamp = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(stamp, (uint)(ulong)since1900.TotalSeconds);
        return [0x24, 2, 6, 0xEC, .. new byte[20], .. question[40..48], .. stamp, .. stamp];
    }
}
