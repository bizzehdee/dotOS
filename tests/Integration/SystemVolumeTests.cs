using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The system volume (#77): a copy of the disk image, which keeps what is written, is booted twice beside a disk that also has an EFI
/// partition. file-tests (tests/UserPrograms/FileTests, SystemVolume) checks what is where, and data-app (#74) keeps a file in its own directory; then fsck.fat and mtools look at both. What was killed in
/// between can leave the system volume marked and with harmless damage (#76), since Log writes to it all the time (#78).
/// </summary>
public sealed class SystemVolumeTests
{
    private const int Sector = 512;
    private const int FirstSector = SystemDisk.FirstSector;       // on both disks
    private const int SystemSectors = SystemDisk.Sectors;
    private const int DecoySectors = 40960;
    private const string Text = "written in the first boot";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheVolumeItBootedFromIsTheTop(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-system-{Guid.NewGuid():N}")).FullName;
        var system = Path.Combine(directory, "system.img");
        try
        {
            var decoy = Path.Combine(directory, "decoy.img");
            File.Copy(RepositoryLayout.ScenarioDiskImage("system"), system);
            await using (var file = File.Create(decoy))
                file.SetLength((FirstSector + DecoySectors + 2048) * Sector);
            await RunAsync("bash", "-c", $"printf 'label: gpt\\nstart={FirstSector}, size={DecoySectors}, type=uefi\\n' | sfdisk --quiet \"$1\"", "sfdisk", decoy);
            await RunAsync("mkfs.fat", "-F", "32", "-n", "DECOY", "-s", "1", "--offset", $"{FirstSector}", decoy, $"{DecoySectors / 2}");

            var transcripts = string.Empty;
            var secrets = new List<string>();
            foreach (var boot in new[] { "first", "same or a later" })
            {
                await using var qemu = Qemu.StartTestImage(arch, image: system, qemuArguments:
                    [.. CapabilityTests.FourCpus, "-drive", $"if=none,id=dkdecoy,format=raw,file={decoy}", "-device", "virtio-blk-pci,drive=dkdecoy,disable-legacy=on"]);
                var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
                transcripts += result.Transcript;
                Assert.False(result.TimedOut, $"{arch}: the system scenario did not finish.\n{result.Transcript}");
                var lines = SerialOutput.Lines(result.StandardOutput);
                var before = boot == "first" ? 0 : 5;
                foreach (var expected in (string[])
                [
                    .. Enumerable.Range(before + 1, 5).Select(run => $"user data-app: run {run}: kept its file and stayed in its directory"),
                    "user filesystem: \\S+\\.p1 is mounted at /, fat32 'DOTKERNEL'",
                    $"user file-tests: system 1: everything was as it should be in the {boot} boot",
                    "user file-tests: system 2: everything was as it should be in the same or a later boot",
                    "user file-tests: system 3: everything was as it should be in the same or a later boot",
                    "user file-tests: system 4: everything was as it should be in the same or a later boot",
                    boot == "first" ? "user init: log-config: the keymap was set in the first boot" : "user init: log-config: the keymap is still the one of the boot before",
                    "init exited with status 0",
                ])
                {
                    Assert.True(SerialOutput.HasLine(lines, expected), $"{arch}: no line '{expected}'.\n{result.Transcript}");
                }

                Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
                secrets.Add(await ReadAddressSecretAsync());
            }

            // The addresses that Network makes of it are the same after each boot (#88).
            Assert.Equal(secrets[0], secrets[1]);
            Assert.DoesNotContain(secrets[0], transcripts);

            await CheckAsync(system, SystemSectors, transcripts, wasKilled: true, "/Home/kept between boots.txt", "/Data/last.txt");
            var runs = Path.Combine(directory, "runs.txt");
            await RunAsync("mcopy", "-i", system + ".fat", "::/Data/data-app/runs.txt", runs);
            Assert.Equal("xxxxxxxxxx", await File.ReadAllTextAsync(runs, cancellation));

            // The log of both boots (#78): everything up to the end of each, and an audit chain without a gap.
            var events = Path.Combine(directory, "events.log");
            await RunAsync("mcopy", "-i", system + ".fat", "::/System/Logs/events-000001.log", events);
            var logged = await File.ReadAllTextAsync(events, cancellation);
            Assert.Equal(2, logged.Split("|system.log|the log begins here\n").Length - 1);
            Assert.Equal(2, Regex.Count(logged, "\\|kernel\\|user file-tests: system 4: everything was as it should be"));
            Assert.DoesNotContain("events were lost", logged);
            var audit = Path.Combine(directory, "audit.log");
            await RunAsync("mcopy", "-i", system + ".fat", "::/System/Logs/audit-000001.log", audit);
            var records = (await File.ReadAllTextAsync(audit, cancellation)).TrimEnd('\n').Split('\n');
            Assert.Equal("dotkernel-audit 1 " + new string('0', 64), records[0]);
            var chain = new byte[32];
            foreach (var record in records.Skip(1))
            {
                chain = SHA256.HashData([.. chain, .. Encoding.ASCII.GetBytes(record[65..])]);
                Assert.True(record.StartsWith(Convert.ToHexString(chain).ToLowerInvariant() + " ", StringComparison.Ordinal), $"{arch}: the audit chain breaks at '{record}'");
            }

            Assert.True(records.Count(record => record.Contains("|system.device|", StringComparison.Ordinal)) >= 2, $"{arch}: too few audit records:\n{string.Join('\n', records)}");
            await CheckAsync(decoy, DecoySectors, transcripts, wasKilled: false, "/data.txt");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        async Task<string> ReadAddressSecretAsync()
        {
            var volume = Path.Combine(directory, "after a boot.fat");
            await SystemDisk.ExtractAsync(system, FirstSector, SystemSectors, volume, cancellation);
            var read = await ExternalProcess.RunAsync("mtype", ["-i", volume, "::/System/Config/system.network.a"], directory, TimeSpan.FromSeconds(60), cancellation);
            // Not shown when it fails: it is a secret on a real machine, and tests should not teach otherwise.
            var secret = Regex.Match(read.StandardOutput, "^address-secret = ([0-9a-f]{64})\r?$", RegexOptions.Multiline);
            Assert.True(secret.Success, $"{arch}: Network kept no secret for its addresses.");
            return secret.Groups[1].Value;
        }

        async Task RunAsync(string program, params string[] arguments)
        {
            var result = await ExternalProcess.RunAsync(program, arguments, directory, TimeSpan.FromSeconds(60), cancellation);
            Assert.True(result.ExitCode == 0, $"{program} {string.Join(' ', arguments)}: {result.Transcript}");
        }

        async Task CheckAsync(string image, long sectors, string transcripts, bool wasKilled, params string[] files)
        {
            var volume = image + ".fat";
            await SystemDisk.ExtractAsync(image, FirstSector, sectors, volume, cancellation);

            var check = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, TimeSpan.FromSeconds(60), cancellation);
            var said = string.Concat(FsckReport.Lines(check.StandardOutput, volume).Select(line => line + "\n"));
            var isFine = wasKilled ? check.ExitCode is 0 or 1 && FsckReport.IsHarmless(said) : check.ExitCode == 0 && said.Length == 0;
            Assert.True(isFine, $"{arch}, {image}: {check.Transcript}\n{transcripts}");
            foreach (var file in files)
            {
                var into = Path.Combine(directory, "read back");
                await RunAsync("mcopy", "-n", "-i", volume, "::" + file, into);
                Assert.Equal(Text, await File.ReadAllTextAsync(into, cancellation));
            }
        }
    }
}
