using System.Text.RegularExpressions;

namespace DotOS.Tools.Dk;

/// <summary>What <c>dk</c> was asked to do (#47), parsed and checked, before any app is looked at.</summary>
public sealed record DkCommand(string Verb, string? Root, bool Print, string? Arch, IReadOnlyList<string> AppDirectories, int? Cpus, string? Scenario, int? DeployPort, string? Package,
    int? DebugPort = null, string? App = null, string? Program = null, IReadOnlyList<string>? GdbArguments = null,
    string? Project = null, string? Version = null, string? Output = null);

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
               dk [--root DIR] [--print] run --arch x64|arm64|riscv64 [--smp N] [--scenario NAME] [--deploy-port N] [--debug-port N]
               dk [--root DIR] [--print] package PROJECT_DIR [--arch x64|arm64|riscv64|all] [--version N.N.N] [--output FILE]
               dk deploy PACKAGE [--port N]
               dk [--root DIR] debug APP [--port N] [--program FILE] [-- GDB arguments]
          image      build the disk images (build/build.sh), with each --app project compiled, signed and added to the initrd
          run        boot a built disk image under QEMU (build/run.sh)
          package    compile, sign and pack one app or driver into a .dkpkg file (build/package.sh), and nothing else. Without --version an app has its
                     project's; a driver always has its own. Without --output it is in the project's bin
          deploy     install a .dkpkg file in a machine that dk run --deploy-port started, whose owner has to allow it (port 4445 unless given)
          debug      open GDB on an app that runs in a machine that dk run --debug-port started, whose owner has to allow it (port 4446 unless given).
                     APP is its name, or its number. FILE is the program with its debug information, when it is not where
                     dk image and dk package leave it
          --root     the dotOS checkout; otherwise DOTOS_ROOT, otherwise the nearest one above this directory
          --print    print the command instead of running it
        """;

    public const int DefaultDeployPort = 4445;
    public const int DefaultDebugPort = 4446;

    // The programs every initrd already has; an app may not take their names.
    private static readonly string[] Reserved = ["init", "test-driver", "name", "name-tests", "api-native", "greeter-app", "syscall-fuzzer", "kernel-tests", "hello-app", "dotos-build"];
    private static readonly string[] Arches = ["x64", "arm64", "riscv64"];

    public static bool TryParse(IReadOnlyList<string> args, out DkCommand? command, out string error)
    {
        command = null;
        error = "";
        string? verb = null, root = null, arch = null, scenario = null, package = null, app = null, program = null, project = null, version = null, output = null;
        int? cpus = null, deployPort = null, debugPort = null, port = null;
        string[]? gdbArguments = null;
        var print = false;
        var apps = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg == "--" && verb == "debug")
            {
                gdbArguments = [.. args.Skip(i + 1)];
                break;
            }

            switch (arg)
            {
                case "--print":
                    print = true;
                    continue;
                case "--root" or "--arch" or "--app" or "--smp" or "--scenario" or "--deploy-port" or "--debug-port" or "--port" or "--program" or "--version" or "--output":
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
                    else if (arg == "--program")
                        program = value;
                    else if (arg == "--version")
                        version = value;
                    else if (arg == "--output")
                        output = value;
                    else if (arg is "--deploy-port" or "--debug-port" or "--port")
                    {
                        if (!ushort.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number == 0)
                        {
                            error = arg + " must be a number from 1 to 65535";
                            return false;
                        }

                        if (arg == "--port")
                            port = number;
                        else if (arg == "--debug-port")
                            debugPort = number;
                        else
                            deployPort = number;
                    }
                    else if (int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 64)
                        cpus = n;
                    else
                    {
                        error = "--smp must be a number from 1 to 64";
                        return false;
                    }

                    continue;
            }

            if (verb == "deploy" && package == null && !arg.StartsWith('-'))
            {
                package = arg;
                continue;
            }

            if (verb == "package" && project == null && !arg.StartsWith('-'))
            {
                project = arg;
                continue;
            }

            if (verb == "debug" && app == null && !arg.StartsWith('-'))
            {
                app = arg;
                continue;
            }

            if (arg.StartsWith('-') || verb != null)
            {
                error = "unknown argument '" + arg + "'";
                return false;
            }

            verb = arg;
        }

        if (verb != null && verb != "run" && (deployPort ?? debugPort) != null)
        {
            error = (deployPort != null ? "--deploy-port" : "--debug-port") + " belongs to dk run";
            return false;
        }

        if (verb != null && verb != "deploy" && verb != "debug" && port != null)
        {
            error = "--port belongs to dk deploy and dk debug";
            return false;
        }

        if (verb != null && verb != "debug" && program != null)
        {
            error = "--program belongs to dk debug";
            return false;
        }

        if (verb != null && verb != "package" && (version ?? output) != null)
        {
            error = (version != null ? "--version" : "--output") + " belongs to dk package";
            return false;
        }

        switch (verb)
        {
            case "package":
                if (project == null)
                {
                    error = "dk package needs the directory of a project";
                    return false;
                }

                arch ??= "all";
                if (arch != "all" && !Arches.Contains(arch))
                {
                    error = "--arch must be x64, arm64, riscv64 or all";
                    return false;
                }

                if (version != null && !VersionPattern().IsMatch(version))
                {
                    error = "--version must be three numbers, such as 1.0.0";
                    return false;
                }

                if (cpus != null || scenario != null || apps.Count > 0)
                {
                    error = "dk package takes a project, --arch, --version and --output";
                    return false;
                }

                break;
            case "deploy":
                if (package == null)
                {
                    error = "dk deploy needs a package";
                    return false;
                }

                if (arch != null || cpus != null || scenario != null || apps.Count > 0 || print || root != null)
                {
                    error = "dk deploy takes a package and --port";
                    return false;
                }

                deployPort = port ?? DefaultDeployPort;
                break;
            case "debug":
                if (app == null)
                {
                    error = "dk debug needs the name of an app";
                    return false;
                }

                if (!NamePattern().IsMatch(app))
                {
                    error = $"'{app}' cannot be the name of an app";
                    return false;
                }

                if (arch != null || cpus != null || scenario != null || apps.Count > 0 || print)
                {
                    error = "dk debug takes an app, --port, --program, and what is for GDB after --";
                    return false;
                }

                debugPort = port ?? DefaultDebugPort;
                break;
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
                error = "no command: give image, run, package, deploy or debug";
                return false;
            default:
                error = "unknown command '" + verb + "'";
                return false;
        }

        command = new DkCommand(verb, root, print, arch, apps, cpus, scenario, deployPort, package, debugPort, app, program, gdbArguments, project, version, output);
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

    /// <summary>The <c>build/package.sh</c> run for <c>dk package</c>, with both paths absolute: the script runs in the checkout.</summary>
    public static DkPlan Package(DkCommand command, Func<string, string> absolute)
    {
        var arguments = new List<string> { "--arch", command.Arch! };
        if (command.Version != null)
            arguments.AddRange(["--version", command.Version]);
        if (command.Output != null)
            arguments.AddRange(["--output", absolute(command.Output)]);
        arguments.Add(absolute(command.Project!));
        return new DkPlan("build/package.sh", arguments, new Dictionary<string, string>());
    }

    /// <summary>The <c>build/run.sh</c> run for <c>dk run</c>.</summary>
    public static DkPlan Run(DkCommand command)
    {
        var arguments = new List<string> { "--arch", command.Arch! };
        if (command.Scenario != null)
            arguments.AddRange(["--scenario", command.Scenario]);
        if (command.DeployPort != null)
            arguments.AddRange(["--deploy-port", command.DeployPort.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (command.DebugPort != null)
            arguments.AddRange(["--debug-port", command.DebugPort.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        if (command.Cpus != null)
            arguments.AddRange(["--", "-smp", command.Cpus.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return new DkPlan("build/run.sh", arguments, new Dictionary<string, string>());
    }

    /// <summary>Where a program with its debug information may be: from <c>dk package</c>, which is called as its project is, and from <c>dk image</c>.</summary>
    public static IReadOnlyList<string> ProgramFiles(string root, string arch, string name)
    {
        var packaged = Path.Combine(root, "out", arch, "packaged", "symbols");
        List<string> files = Directory.Exists(packaged)
            ? [.. Directory.EnumerateFiles(packaged).Where(file => string.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase))] : [];
        files.Add(Path.Combine(root, "out", arch, "symbols", name));
        return files;
    }

    /// <summary>
    /// GDB for <c>dk debug</c>, on an app that is attached already. An editor, which asks for one of GDB's machine interfaces, connects GDB itself.
    /// </summary>
    public static IReadOnlyList<string> Gdb(DebuggedApp app, string printers, int port, IReadOnlyList<string> extra)
    {
        List<string> arguments = ["-q", "-iex", "source " + printers, app.Program];
        if (!extra.Any(argument => argument == "-i" || argument.StartsWith("--interpreter", StringComparison.Ordinal) || argument.StartsWith("-i=", StringComparison.Ordinal)))
            arguments.AddRange(["-ex", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"target remote 127.0.0.1:{port}")]);
        arguments.AddRange(extra);
        return arguments;
    }

    /// <summary>The checkout: --root, then DOTOS_ROOT, then the nearest directory above <paramref name="start"/> that has build/build.sh.</summary>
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

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,8})(\.(0|[1-9][0-9]{0,8})){2}\z")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex ScenarioPattern();
}
