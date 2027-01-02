using System.Diagnostics;

namespace DotOS.Tools.Dk;

/// <summary>What the computer that <c>dk</c> runs on is. WSL is Linux.</summary>
public enum HostSystem
{
    Linux,
    MacOS,
    Windows,
}

/// <summary>
/// How the checkout's scripts are started on this computer (#209): on Linux as they are, on macOS with Homebrew's bash, as its own is too old, and on Windows with MSYS2's,
/// whose tools the scripts use. build/lib/host.sh is the scripts' side.
/// </summary>
/// <param name="Bash">Null when a script starts by itself.</param>
/// <param name="Directories">Where the tools are that dk itself starts, to be looked at before the others.</param>
public sealed record ScriptHost(HostSystem System, string? Bash, IReadOnlyList<string> Directories, string Environment)
{
    public const string BashVariable = "DOTOS_BASH";
    private static readonly string[] HomebrewDirectories = ["/opt/homebrew", "/usr/local"];
    private const string MsysDirectory = @"C:\msys64";
    private const string MsysBash = @"\usr\bin\bash.exe";

    /// <summary>The system that this runs on.</summary>
    public static HostSystem Current => OperatingSystem.IsWindows() ? HostSystem.Windows : OperatingSystem.IsMacOS() ? HostSystem.MacOS : HostSystem.Linux;

    /// <param name="given">The value of <see cref="BashVariable"/>.</param>
    /// <param name="problem">What to install, when there is no bash for the scripts.</param>
    public static ScriptHost? Find(HostSystem system, bool isArm64, string? given, Func<string, bool> exists, out string problem)
    {
        problem = "";
        given = string.IsNullOrEmpty(given) ? null : given;
        if (given != null && !exists(given))
        {
            problem = $"there is no file '{given}', which {BashVariable} names";
            return null;
        }

        switch (system)
        {
            case HostSystem.Linux:
                return new ScriptHost(system, given, [], "");
            case HostSystem.MacOS:
                var bash = given ?? HomebrewDirectories.Select(each => each + "/bin/bash").FirstOrDefault(exists);
                if (bash == null)
                {
                    problem = "the scripts need bash 4.4 or later, and macOS has 3.2: install it with 'brew install bash', or name another in " + BashVariable;
                    return null;
                }

                return new ScriptHost(system, bash, [.. HomebrewDirectories.Where(each => exists(each + "/bin/bash")).SelectMany(each => new[] { each + "/bin", each + "/opt/llvm/bin" })], "");
            default:
                // That one starts WSL, whose paths are others.
                if (given != null && given.Contains(@"\system32\", StringComparison.OrdinalIgnoreCase))
                {
                    problem = $"{BashVariable} names the bash of WSL: run dk in WSL itself, or name that of MSYS2";
                    return null;
                }

                bash = given ?? MsysDirectory + MsysBash;
                if (!exists(bash))
                {
                    problem = $"the scripts need MSYS2, which is not in {MsysDirectory}: install it with 'winget install MSYS2.MSYS2', or name its bash.exe in {BashVariable}";
                    return null;
                }

                if (!bash.EndsWith(MsysBash, StringComparison.OrdinalIgnoreCase))
                {
                    problem = $"{BashVariable} has to end with {MsysBash}, as that of MSYS2 does";
                    return null;
                }

                var root = bash[..^MsysBash.Length];
                var environment = isArm64 ? "CLANGARM64" : "UCRT64";
                return new ScriptHost(system, bash, [$@"{root}\{environment.ToLowerInvariant()}\bin", root + @"\usr\bin"], environment);
        }
    }

    /// <summary>What starts <paramref name="script"/>, in the directory it is to run in.</summary>
    public ProcessStartInfo Start(string script, IEnumerable<string> arguments, string directory)
    {
        var start = new ProcessStartInfo(Bash ?? script) { UseShellExecute = false, WorkingDirectory = directory };
        if (System == HostSystem.Windows)
        {
            // As a login shell it finds the tools of its environment, here those of Windows too, and stays in the directory.
            start.ArgumentList.Add("-l");
            (start.Environment["MSYSTEM"], start.Environment["CHERE_INVOKING"], start.Environment["MSYS2_PATH_TYPE"]) = (Environment, "1", "inherit");
        }

        if (Bash != null)
            start.ArgumentList.Add(ForScript(script));
        foreach (var argument in arguments)
            start.ArgumentList.Add(ForScript(argument));
        return start;
    }

    /// <summary>A path of Windows as both bash and the programs of Windows take it.</summary>
    public string ForScript(string text) => System == HostSystem.Windows ? text.Replace('\\', '/') : text;
}
