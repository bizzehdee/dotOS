using DotOS.Tests.Integration.Infrastructure;
using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>How the scripts start on each kind of computer (#209), and what somebody is told who has not got what they need.</summary>
public sealed class ScriptHostTests
{
    private const string Msys = @"C:\msys64\usr\bin\bash.exe";

    [Fact]
    public void OnLinuxAScriptStartsByItself()
    {
        var start = Find(HostSystem.Linux, null)!.Start("/r/build/run.sh", [@"a\b"], "/r");
        Assert.Equal(("/r/build/run.sh", "/r"), (start.FileName, start.WorkingDirectory));
        Assert.Equal([@"a\b"], start.ArgumentList);
    }

    [Theory]
    [InlineData("/opt/homebrew")]
    [InlineData("/usr/local")]
    public void OnMacOSItIsHomebrewsBash(string homebrew)
    {
        var host = Find(HostSystem.MacOS, null, homebrew + "/bin/bash")!;
        var start = host.Start("/r/build/run.sh", ["--arch", "x64"], "/r");
        Assert.Equal(homebrew + "/bin/bash", start.FileName);
        Assert.Equal(["/r/build/run.sh", "--arch", "x64"], start.ArgumentList);
        Assert.Equal([homebrew + "/bin", homebrew + "/opt/llvm/bin"], host.Directories);
    }

    [Theory]
    [InlineData(false, "UCRT64", @"C:\msys64\ucrt64\bin")]
    [InlineData(true, "CLANGARM64", @"C:\msys64\clangarm64\bin")]
    public void OnWindowsItIsMsysWithPathsThatBothSidesTake(bool isArm64, string environment, string tools)
    {
        var host = ScriptHost.Find(HostSystem.Windows, isArm64, null, path => path == Msys, out _)!;
        var start = host.Start(@"D:\dotOS\build/package.sh", ["--output", @"C:\Users\x\a.dkpkg"], @"D:\dotOS");
        Assert.Equal(Msys, start.FileName);
        Assert.Equal(["-l", "D:/dotOS/build/package.sh", "--output", "C:/Users/x/a.dkpkg"], start.ArgumentList);
        Assert.Equal((environment, "1", "inherit"), (start.Environment["MSYSTEM"], start.Environment["CHERE_INVOKING"], start.Environment["MSYS2_PATH_TYPE"]));
        Assert.Equal(tools, host.Directories[0]);
        Assert.Equal("Hello=D:/x/Hello", host.ForScript(@"Hello=D:\x\Hello"));
    }

    [Fact]
    public void AnotherBashCanBeNamed()
    {
        Assert.Equal("/b", Find(HostSystem.Linux, "/b", "/b")!.Bash);
        Assert.Equal("/b", Find(HostSystem.MacOS, "/b", "/b")!.Bash);
        Assert.Equal(@"E:\m\ucrt64\bin", Find(HostSystem.Windows, @"E:\m\usr\bin\bash.exe", @"E:\m\usr\bin\bash.exe")!.Directories[0]);
    }

    [Theory]
    [InlineData(HostSystem.MacOS, null, "brew install bash")]
    [InlineData(HostSystem.Windows, null, "winget install MSYS2.MSYS2")]
    [InlineData(HostSystem.Windows, @"C:\Windows\System32\bash.exe", "the bash of WSL")]
    [InlineData(HostSystem.Windows, @"C:\Git\bin\bash.exe", "has to end with")]
    [InlineData(HostSystem.Linux, "/none", "there is no file '/none'")]
    public void WhatIsMissingIsSaid(HostSystem system, string? given, string expected)
    {
        Assert.Null(ScriptHost.Find(system, false, given, path => path == given && path != "/none", out var problem));
        Assert.Contains(expected, problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Linux", "linux")]
    [InlineData("Darwin", "macos")]
    [InlineData("MSYS_NT-10.0-26100", "windows")]
    [InlineData("MINGW64_NT-10.0-22631-ARM64", "windows")]
    [InlineData("CYGWIN_NT-10.0", "")]
    [InlineData("FreeBSD", "")]
    public async Task TheScriptsKnowWhereTheyAre(string system, string expected)
    {
        var result = await BashAsync($". build/lib/host.sh; dk_host_of '{system}' || true");
        Assert.Equal((0, expected), (result.ExitCode, result.StandardOutput.TrimEnd()));
    }

    /// <summary>The scripts' side of each host, with made-up tools in the place of those that only that host has.</summary>
    [Theory]
    [InlineData("MSYS_NT-10.0", "C:/r|C:/x y/f|--force-local|4;|[/c/a@@1M][::][/c/b][-o]|x64 arm64")]
    [InlineData("Linux", "/|/x y/f||5;|[C:/a@@1M][::][C:/b][-o]|x64 arm64 riscv64")]
    [InlineData("Darwin", "/|/x y/f||5;|[C:/a@@1M][::][C:/b][-o]|x64 arm64")]
    public async Task EachHostHasItsPaths(string system, string expected)
    {
        var bin = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "hosts-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            await StandInAsync(bin, "uname", $"echo '{system}'");
            await StandInAsync(bin, "cygpath", "case \"$1\" in -am) printf 'C:%s\\n' \"$2\" ;; *) printf '/c%s\\n' \"${2#?:}\" ;; esac");
            await StandInAsync(bin, "dotnet", "printf 'one\\r\\n'");
            await StandInAsync(bin, "mcopy", "printf '[%s]' \"$@\"");
            await StandInAsync(bin, "realpath", "printf '%s\\n' \"$1\"");
            await StandInAsync(bin, "brew", "echo /none");
            // `pwd -W` is MSYS2's own.
            var result = await BashAsync($$"""
                PATH="{{bin}}:$PATH"; root=$PWD; dk_repo_root=/
                pwd() { if [ "${1:-}" = -W ]; then printf 'C:/r\n'; else builtin pwd; fi; }
                . "$root/build/lib/host.sh"; . "$root/build/lib/messages.sh"; . "$root/build/lib/arch.sh"
                printf '%s|%s|%s|%s;|' "$dk_repo_root" "$(dk_full_path '/x y/f')" "${TAR_OPTIONS:-}" "$(dotnet x | wc -c | tr -d ' ')"
                mcopy C:/a@@1M :: C:/b -o; printf '|'; dk_arch_list all 2>/dev/null | tr '\n' ' '
                """);
            Assert.Equal(expected, result.StandardOutput.TrimEnd());
        }
        finally
        {
            Directory.Delete(bin, recursive: true);
        }
    }

    /// <summary>With nothing but bash and the plainest tools each row is missing, and the last line says what to type.</summary>
    [Theory]
    [InlineData("apt-get", "Linux", "sudo apt install bzip2 clang cmake curl gdb-multiarch gdisk git lld llvm make mtools")]
    [InlineData("dnf", "Linux", "sudo dnf install bzip2 clang cmake curl gdb gdisk git lld llvm make mtools")]
    [InlineData("brew", "Darwin", "brew install bzip2 curl gdb gptfdisk lld llvm mtools qemu xz")]
    [InlineData("pacman", "MINGW64_NT-10.0", "pacman -S bzip2 curl gptfdisk mingw-w64-ucrt-x86_64-clang mingw-w64-ucrt-x86_64-gdb-multiarch mingw-w64-ucrt-x86_64-lld mingw-w64-ucrt-x86_64-llvm-tools mingw-w64-ucrt-x86_64-qemu mtools xz")]
    public async Task TheDoctorSaysWhatToInstall(string manager, string system, string expected)
    {
        var bin = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "doctor-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            foreach (var tool in (string[])["sed", "sort", "tr", "dirname", "basename"])
                File.CreateSymbolicLink(Path.Combine(bin, tool), "/usr/bin/" + tool);
            await StandInAsync(bin, "uname", $"echo '{system}'");
            await StandInAsync(bin, manager, "echo /none");
            await StandInAsync(bin, "cygpath", "echo \"$2\"");
            var result = await BashAsync($"PATH='{bin}'; pwd() {{ builtin pwd; }}; set --; BASH_SOURCE=; . build/doctor.sh");
            Assert.True(result.ExitCode == 1 && result.StandardOutput.Contains("To install what is missing:\n  " + expected, StringComparison.Ordinal), result.Transcript);
            Assert.Contains("missing  .NET SDK 11.", result.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("  ok ", result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(bin, recursive: true);
        }
    }

    private static ScriptHost? Find(HostSystem system, string? given, params string[] files) => ScriptHost.Find(system, false, given, files.Contains, out _);

    private static Task<ProcessResult> BashAsync(string text) =>
        ExternalProcess.RunAsync("bash", ["-c", "set -euo pipefail; " + text], RepositoryLayout.RepositoryRoot, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

    private static async Task StandInAsync(string directory, string name, string script)
    {
        var file = Path.Combine(directory, name);
        await File.WriteAllTextAsync(file, "#!/bin/bash\n" + script + "\n", TestContext.Current.CancellationToken);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
