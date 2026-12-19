using System.Text.RegularExpressions;

namespace DotKernel.Tools.Dk;

/// <summary>What <c>dk</c> was asked to do (#47), parsed and checked, before any app is looked at.</summary>
public sealed record DkCommand(string Verb, string? Root, bool Print, string? Arch, IReadOnlyList<string> AppDirectories, int? Cpus, string? Scenario);

/// <summary>One script run: the script under the repository root, its arguments, and its extra environment.</summary>
public sealed record DkPlan(string Script, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>The command as a person would type it, for <c>--print</c>.</summary>
    public string Describe()
    {
        var parts = Environment.Select(pair => pair.Key + "=" + Quote(pair.Value)).ToList();
        parts.Add(Script);
        parts.AddRange(Arguments.Select(Quote));
        return string.Join(" ", parts);
    }

    private static string Quote(string value) =>
        value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || "/._-=:".Contains(c)) ? value : "'" + value.Replace("'", "'\\''") + "'";
}

/// <summary>
/// The pure part of <c>dk</c> (#47): parses its arguments and turns a command into the build script run it means. Names
/// and paths reach a shell script, so each is checked against a strict pattern instead of being quoted.
/// </summary>
public static partial class DkCommandLine
{
    public const string Usage = """
        usage: dk [--root DIR] [--print] image [--arch x64|arm64|riscv64|all] [--app PROJECT_DIR]...
               dk [--root DIR] [--print] run --arch x64|arm64|riscv64 [--smp N] [--scenario NAME]
          image      build the disk images (build/build.sh), with each --app project compiled, signed and added to the initrd
          run        boot a built disk image under QEMU (build/run.sh)
          --root     the DotKernel checkout; otherwise DOTKERNEL_ROOT, otherwise the nearest one above this directory
          --print    print the command instead of running it
        """;

    // The programs every initrd already has; an app may not take their names.
    private static readonly string[] Reserved = ["init", "test-driver", "name", "name-tests", "api-native", "greeter-app", "syscall-fuzzer", "kernel-tests", "hello-app", "dotkernel-build"];
    private static readonly string[] Arches = ["x64", "arm64", "riscv64"];

    public static bool TryParse(IReadOnlyList<string> args, out DkCommand? command, out string error)
    {
        command = null;
        error = "";
        string? verb = null, root = null, arch = null, scenario = null;
        int? cpus = null;
        var print = false;
        var apps = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--print":
                    print = true;
                    continue;
                case "--root" or "--arch" or "--app" or "--smp" or "--scenario":
                    if (i + 1 >= args.Count)
                    {
                        error = arg + " needs a value";
                        return false;
                    }

                    var value = args[++i];
                    if (arg == "--root")
                        root = value;
                    else if (arg == "--arch")
                        arch = value;
                    else if (arg == "--app")
                        apps.Add(value);
                    else if (arg == "--scenario")
                        scenario = value;
                    else if (int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 64)
                        cpus = n;
                    else
                    {
                        error = "--smp must be a number from 1 to 64";
                        return false;
                    }

                    continue;
            }

            if (arg.StartsWith('-') || verb != null)
            {
                error = "unknown argument '" + arg + "'";
                return false;
            }

            verb = arg;
        }

        switch (verb)
        {
            case "image":
                arch ??= "all";
                if (arch != "all" && !Arches.Contains(arch))
                {
                    error = "--arch must be x64, arm64, riscv64 or all";
                    return false;
                }

                if (cpus != null || scenario != null)
                {
                    error = "--smp and --scenario belong to dk run";
                    return false;
                }

                break;
            case "run":
                if (arch == null || !Arches.Contains(arch))
                {
                    error = "dk run needs --arch x64, arm64 or riscv64";
                    return false;
                }

                if (apps.Count > 0)
                {
                    error = "--app belongs to dk image";
                    return false;
                }

                if (scenario != null && !ScenarioPattern().IsMatch(scenario))
                {
                    error = "--scenario must be lowercase letters, digits and hyphens";
                    return false;
                }

                break;
            case null:
                error = "no command: give image or run";
                return false;
            default:
                error = "unknown command '" + verb + "'";
                return false;
        }

        command = new DkCommand(verb, root, print, arch, apps, cpus, scenario);
        return true;
    }

    /// <summary>Checks an app's name (its assembly's, which becomes its file in the initrd) and its project directory.</summary>
    public static bool TryCheckApp(string name, string directory, out string error)
    {
        error = "";
        if (!NamePattern().IsMatch(name))
            error = $"the app name '{name}' must be letters, digits, '.', '_' and '-', starting with a letter or digit";
        else if (Reserved.Contains(name, StringComparer.OrdinalIgnoreCase))
            error = $"the app name '{name}' is already a program in every initrd";
        else if (!Path.IsPathFullyQualified(directory) || directory.Any(c => char.IsWhiteSpace(c) || c == '=' || char.IsControl(c)))
            error = $"the app directory '{directory}' must be a full path without spaces or '='";
        return error.Length == 0;
    }

    /// <summary>The <c>build/build.sh</c> run for <c>dk image</c>, with checked apps as (name, full directory) pairs.</summary>
    public static DkPlan Image(DkCommand command, IReadOnlyList<(string Name, string Directory)> apps)
    {
        var environment = new Dictionary<string, string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, directory) in apps)
        {
            if (!TryCheckApp(name, directory, out var error))
                throw new ArgumentException(error, nameof(apps));
            if (!names.Add(name))
                throw new ArgumentException($"two apps are both called '{name}'", nameof(apps));
        }

        if (apps.Count > 0)
            environment["DK_APPS"] = string.Join(" ", apps.Select(app => app.Name + "=" + app.Directory.TrimEnd('/')));
        return new DkPlan("build/build.sh", ["--arch", command.Arch!], environment);
    }

    /// <summary>The <c>build/run.sh</c> run for <c>dk run</c>.</summary>
    public static DkPlan Run(DkCommand command)
    {
        var arguments = new List<string> { "--arch", command.Arch! };
        if (command.Scenario != null)
            arguments.AddRange(["--scenario", command.Scenario]);
        if (command.Cpus != null)
            arguments.AddRange(["--", "-smp", command.Cpus.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return new DkPlan("build/run.sh", arguments, new Dictionary<string, string>());
    }

    /// <summary>The checkout: --root, then DOTKERNEL_ROOT, then the nearest directory above <paramref name="start"/> that has build/build.sh.</summary>
    public static string? FindRoot(string? option, string? environment, string start, Func<string, bool> isCheckout)
    {
        if (!string.IsNullOrEmpty(option))
            return isCheckout(option) ? Path.GetFullPath(option) : null;
        if (!string.IsNullOrEmpty(environment))
            return isCheckout(environment) ? Path.GetFullPath(environment) : null;
        for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
        {
            if (isCheckout(directory.FullName))
                return directory.FullName;
        }

        return null;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex ScenarioPattern();
}
