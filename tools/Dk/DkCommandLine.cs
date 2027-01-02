using System.Text.RegularExpressions;

namespace DotOS.Tools.Dk;

/// <summary>What <c>dk</c> was asked to do (#47), parsed and checked, before any app is looked at.</summary>
public sealed record DkCommand(string Verb, string? Root, bool Print, string? Arch, IReadOnlyList<string> AppDirectories, int? Cpus, string? Scenario, int? DeployPort, string? Package,
    int? DebugPort = null, string? App = null, string? Program = null, IReadOnlyList<string>? GdbArguments = null,
    string? Project = null, string? Version = null, string? Output = null, DkMachine? Machine = null, string? Configuration = null,
    bool Start = false, string? Arguments = null, string? HandOver = null, bool UnlessRunning = false, bool Outside = false, bool Wait = false, string? Report = null, bool Follow = false, LogFilter? Filter = null, DkTests? Tests = null);

/// <summary>What else <c>dk run</c> gives the machine (#199). <paramref name="Iommu"/> is the option of run.sh.</summary>
public sealed record DkMachine(IReadOnlyList<DkDevice> Devices, string? Disk, string? Iommu, int? GdbPort, bool HasWindow);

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
    public static string Usage => UsageText.Replace("KNOWN", DkDevices.Known, StringComparison.Ordinal);

    private const string UsageText = """
        usage: dk [--root DIR] [--print] image [--arch x64|arm64|riscv64|all] [--app PROJECT_DIR]...
               dk [--root DIR] [--print] run --arch x64|arm64|riscv64 [--smp N] [--devices LIST] [--disk FILE] [--window]
                  [--deploy-port N] [--debug-port N] [--gdb-port N] [--iommu | --amd-iommu] [--scenario NAME] [--unless-running]
               dk [--root DIR] [--print] package PROJECT_DIR [--arch x64|arm64|riscv64|all] [--version N.N.N]
                  [--configuration Release|Debug] [--output FILE]
               dk [--root DIR] test TEST_PROJECT_DIR --arch x64|arm64|riscv64 [--with PROJECT_DIR]... [--devices LIST] [--timeout SECONDS]
               dk deploy PACKAGE [--port N] [--wait]
               dk [--root DIR] debug APP [--start [--arguments TEXT]] [--port N] [--program FILE] [--hand-over DIR | -- GDB arguments]
               dk [--root DIR] debug NAME --outside --arch x64|arm64|riscv64 [--port N] [--program FILE] [--hand-over DIR | -- GDB arguments]
               dk logs [--follow] [--component NAME] [--level debug|info|warning|error|audit|crash] [--port N]
               dk [--root DIR] symbolize [FILE] [--program FILE]
               dk [--root DIR] doctor
          image      build the disk images (build/build.sh), with each --app project compiled, signed and added to the initrd
          run        boot a built disk image under QEMU (build/run.sh). What the system writes is gone afterwards, except with --disk, whose FILE is made
                     from that image the first time. --window shows the display. --gdb-port waits there for a debugger of the kernel.
                     --unless-running does nothing when the port for packages or for a debugger is in use, as by a machine that runs already.
                     LIST is names with commas between them, of
                     KNOWN
          package    compile, sign and pack one app or driver into a .dkpkg file (build/package.sh), and nothing else. Without --version an app has its
                     project's; a driver always has its own. Without --output it is in the project's bin.
                     With --configuration Debug nothing is optimised, so that a debugger finds every local variable; the package says so,
                     and no repository takes it
          test       pack an app or driver that is made of tests, run it in a machine without a display, and print what came of each. Each --with project
                     is installed before it, and started if it is an app. It gives 0 when all passed, 1 when one failed, 2 when nothing was tested,
                     3 after a crash or an early end, 4 when the system itself stopped, and 5 after --timeout (300 unless given); with any but 0
                     the machine's output is printed too. dk answers the machine's questions to its owner with yes
          deploy     install a .dkpkg file in a machine that dk run --deploy-port started, whose owner has to allow it (port 4445 unless given).
                     --wait also waits for a machine that is being started
          debug      open GDB on an app that runs in a machine that dk run --debug-port started, whose owner has to allow it (port 4446 unless given).
                     APP is its name, or its number. FILE is the program with its debug information, when it is not where
                     dk image and dk package leave it. --start starts the app, with TEXT for its arguments, and stops before its first instruction.
                     --hand-over starts no GDB: the app stays stopped for the next one on the port, and DIR gets its program and setup.gdb,
                     a script for that GDB.
                     --outside is for a driver, service or app in a machine that dk run --gdb-port started, each time that it starts there. It needs no
                     yes, and stops the whole machine (port 1234 unless given). With --hand-over the machine ends with the debugger
          logs       print what the system logged in a machine that dk run --debug-port started, whose owner has to allow it (port 4446 unless given),
                     and with --follow also what it logs from then on. NAME is that of a component, such as app.hello or system.time, or its
                     beginning up to a dot, such as driver. --level leaves out what matters less
          symbolize  print a crash report, or a log with some in it, from FILE or standard input, with the method and line under each place in a
                     program. It finds the program by its build, or takes that of --program
          doctor     say which tools this computer lacks for all of this, and how to get them
          --root     the dotOS checkout; otherwise DOTOS_ROOT, otherwise the nearest one above this directory
          --print    print the command instead of running it
        """;

    public const int DefaultDeployPort = 4445;
    public const int DefaultDebugPort = 4446;
    public const int DefaultGdbPort = 1234;
    private const int DefaultTimeout = 300;
    private const int MaxTimeout = 24 * 60 * 60;

    // The programs every initrd already has; an app may not take their names.
    private static readonly string[] Reserved = ["init", "test-driver", "name", "name-tests", "api-native", "greeter-app", "syscall-fuzzer", "kernel-tests", "hello-app", "dotos-build"];
    private static readonly string[] Arches = ["x64", "arm64", "riscv64"];

    public static bool TryParse(IReadOnlyList<string> args, out DkCommand? command, out string error)
    {
        command = null;
        error = "";
        string? verb = null, root = null, arch = null, scenario = null, package = null, app = null, program = null, project = null, version = null, output = null, disk = null, iommu = null, configuration = null;
        string? runOnly = null;             // the first option given that only dk run has
        IReadOnlyList<DkDevice>? devices = null;
        int? timeout = null;
        var with = new List<string>();
        var hasWindow = false;
        bool start = false, unlessRunning = false, outside = false, wait = false;
        string? arguments = null, handOver = null, report = null, component = null;
        int? level = null;
        var follow = false;
        int? gdbPort = null;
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
                case "--window":
                    runOnly ??= arg;
                    hasWindow = true;
                    continue;
                case "--unless-running":
                    runOnly ??= arg;
                    unlessRunning = true;
                    continue;
                case "--outside":
                    outside = true;
                    continue;
                case "--wait":
                    wait = true;
                    continue;
                case "--follow":
                    follow = true;
                    continue;
                case "--start":
                    start = true;
                    continue;
                case "--iommu" or "--amd-iommu":
                    if (iommu != null && iommu != arg)
                    {
                        error = "a machine has one IOMMU: give --iommu or --amd-iommu";
                        return false;
                    }

                    runOnly ??= arg;
                    iommu = arg;
                    continue;
                case "--root" or "--arch" or "--app" or "--smp" or "--scenario" or "--deploy-port" or "--debug-port" or "--port" or "--program" or "--version" or "--output" or "--configuration"
                    or "--devices" or "--disk" or "--gdb-port" or "--arguments" or "--hand-over" or "--component" or "--level" or "--with" or "--timeout":
                    if (i + 1 >= args.Count)
                    {
                        error = arg + " needs a value";
                        return false;
                    }

                    var value = args[++i];
                    if (arg is "--disk" or "--gdb-port")
                        runOnly ??= arg;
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
                    else if (arg == "--arguments")
                        arguments = value;
                    else if (arg == "--hand-over")
                        handOver = value;
                    else if (arg == "--component")
                        component = value;
                    else if (arg == "--with")
                        with.Add(value);
                    else if (arg == "--timeout")
                    {
                        if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > MaxTimeout)
                        {
                            error = $"--timeout must be a number of seconds from 1 to {MaxTimeout}";
                            return false;
                        }

                        timeout = seconds;
                    }
                    else if (arg == "--level")
                    {
                        level = Array.IndexOf([.. SystemEvent.Levels], value);
                        if (level < 0)
                        {
                            error = "--level must be one of " + string.Join(", ", SystemEvent.Levels);
                            return false;
                        }
                    }
                    else if (arg == "--version")
                        version = value;
                    else if (arg == "--configuration")
                        configuration = value;
                    else if (arg == "--output")
                        output = value;
                    else if (arg == "--disk")
                        disk = value;
                    else if (arg == "--devices")
                    {
                        if (!DkDevices.TryParse(value, out var more, out error))
                            return false;
                        devices = more;
                    }
                    else if (arg is "--gdb-port" or "--deploy-port" or "--debug-port" or "--port")
                    {
                        if (!ushort.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number == 0)
                        {
                            error = arg + " must be a number from 1 to 65535";
                            return false;
                        }

                        if (arg == "--port")
                            port = number;
                        else if (arg == "--gdb-port")
                            gdbPort = number;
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

            if (verb is "package" or "test" && project == null && !arg.StartsWith('-'))
            {
                project = arg;
                continue;
            }

            if (verb == "symbolize" && report == null && (arg == "-" || !arg.StartsWith('-')))
            {
                report = arg;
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

        if (verb != null && verb != "run" && runOnly != null)
        {
            error = runOnly + " belongs to dk run";
            return false;
        }

        if (verb is not (null or "run" or "test") && devices != null)
        {
            error = "--devices belongs to dk run and dk test";
            return false;
        }

        if (verb is not (null or "test") && (with.Count != 0 || timeout != null))
        {
            error = (with.Count != 0 ? "--with" : "--timeout") + " belongs to dk test";
            return false;
        }

        if (verb is not (null or "deploy" or "debug" or "logs") && port != null)
        {
            error = "--port belongs to dk deploy, dk debug and dk logs";
            return false;
        }

        if (verb is not (null or "logs") && (follow || component != null || level != null))
        {
            error = (follow ? "--follow" : component != null ? "--component" : "--level") + " belongs to dk logs";
            return false;
        }

        if (verb != null && verb != "deploy" && wait)
        {
            error = "--wait belongs to dk deploy";
            return false;
        }

        if (verb != null && verb != "debug" && (start || outside || (arguments ?? handOver) != null || (program != null && verb != "symbolize")))
        {
            error = (program != null && verb != "symbolize" ? "--program" : start ? "--start" : outside ? "--outside" : arguments != null ? "--arguments" : "--hand-over") + " belongs to dk debug";
            return false;
        }

        if (verb != null && verb != "package" && (version ?? output ?? configuration) != null)
        {
            error = (version != null ? "--version" : output != null ? "--output" : "--configuration") + " belongs to dk package";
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

                if (configuration is not (null or "Release" or "Debug"))
                {
                    error = "--configuration must be Release or Debug";
                    return false;
                }

                if (cpus != null || scenario != null || apps.Count > 0)
                {
                    error = "dk package takes a project, --arch, --version, --configuration and --output";
                    return false;
                }

                break;
            case "test":
                if (project == null || arch == null || !Arches.Contains(arch))
                {
                    error = project == null ? "dk test needs the directory of a project that is made of tests" : "dk test needs --arch x64, arm64 or riscv64";
                    return false;
                }

                if (cpus != null || scenario != null || apps.Count > 0 || print)
                {
                    error = "dk test takes a project, --arch, --with, --devices and --timeout";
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

                if (outside && (start || arch == null || !Arches.Contains(arch)))
                {
                    error = start ? "--start is for an app that is debugged from inside, not with --outside" : "--outside needs --arch x64, arm64 or riscv64";
                    return false;
                }

                if ((arch != null && !outside) || cpus != null || scenario != null || apps.Count > 0 || print)
                {
                    error = "dk debug takes an app, --start, --arguments, --port, --program, --hand-over, and what is for GDB after --";
                    return false;
                }

                if (arguments != null && (!start || !arguments.All(c => c is >= ' ' and <= '~')))
                {
                    error = start ? "--arguments must be printable ASCII" : "--arguments goes with --start";
                    return false;
                }

                if (handOver != null && gdbArguments != null)
                {
                    error = "--hand-over starts no GDB, so nothing can be for it after --";
                    return false;
                }

                debugPort = port ?? (outside ? DefaultGdbPort : DefaultDebugPort);
                break;
            case "logs":
                if (arch != null || cpus != null || scenario != null || apps.Count > 0 || print || root != null)
                {
                    error = "dk logs takes --follow, --component, --level and --port";
                    return false;
                }

                debugPort = port ?? DefaultDebugPort;
                break;
            case "symbolize":
                if (arch != null || cpus != null || scenario != null || apps.Count > 0 || print)
                {
                    error = "dk symbolize takes a file and --program";
                    return false;
                }

                break;
            case "doctor":
                if (arch != null || cpus != null || scenario != null || apps.Count > 0 || print)
                {
                    error = "dk doctor takes nothing but --root";
                    return false;
                }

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

                if (disk != null && (scenario != null || gdbPort != null))
                {
                    error = scenario != null ? "--scenario boots an image of its own, and not --disk"
                        : "--gdb-port does not go with --disk: the kernel is at a random address there, and no breakpoint would be hit";
                    return false;
                }

                if (unlessRunning && (deployPort ?? debugPort) == null)
                {
                    error = "--unless-running needs --deploy-port or --debug-port, which is how a machine is found";
                    return false;
                }

                if (iommu == "--amd-iommu" && arch != "x64")
                {
                    error = "--amd-iommu is for x64 only";
                    return false;
                }

                if (hasWindow && iommu != null && arch == "riscv64")
                {
                    error = "QEMU's riscv64 machine has no display beside an IOMMU: give --window or --iommu";
                    return false;
                }

                break;
            case null:
                error = "no command: give image, run, package, test, deploy, debug, logs, symbolize or doctor";
                return false;
            default:
                error = "unknown command '" + verb + "'";
                return false;
        }

        command = new DkCommand(verb, root, print, arch, apps, cpus, scenario, deployPort, package, debugPort, app, program, gdbArguments, project, version, output,
            new DkMachine(devices ?? [], disk, iommu, gdbPort, hasWindow), configuration, start, arguments, handOver, unlessRunning, outside, wait, report, follow,
            new LogFilter(component, level ?? 0), new DkTests(with, TimeSpan.FromSeconds(timeout ?? DefaultTimeout)));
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
        if (command.Configuration != null)
            arguments.AddRange(["--configuration", command.Configuration]);
        if (command.Output != null)
            arguments.AddRange(["--output", absolute(command.Output)]);
        arguments.Add(absolute(command.Project!));
        return new DkPlan("build/package.sh", arguments, new Dictionary<string, string>());
    }

    /// <summary>
    /// The <c>build/run.sh</c> run for <c>dk run</c>, with the full path of each file. <paramref name="display"/> is what QEMU calls a window on this computer.
    /// </summary>
    public static DkPlan Run(DkCommand command, Func<string, string> absolute, string display)
    {
        var machine = command.Machine!;
        var arguments = new List<string> { "--arch", command.Arch! };
        if (command.Scenario != null)
            arguments.AddRange(["--scenario", command.Scenario]);
        if (machine.Disk != null)
            arguments.AddRange(["--image", absolute(machine.Disk)]);
        if (machine.Iommu != null)
            arguments.Add(machine.Iommu);
        Port("--gdb-port", machine.GdbPort);
        Port("--deploy-port", command.DeployPort);
        Port("--debug-port", command.DebugPort);

        List<string> qemu = command.Cpus is { } cpus ? ["-smp", cpus.ToString(System.Globalization.CultureInfo.InvariantCulture)] : [];
        List<DkDevice> devices = [.. machine.Devices.Select(device => device with { File = device.File == null ? null : absolute(device.File) })];
        if (machine.HasWindow)
        {
            qemu.AddRange(["-display", display]);
            // x64 has PS/2, and the other two nothing to type or point with.
            foreach (var name in command.Arch == "x64" ? (string[])[] : ["usb-kbd", "usb-mouse"])
            {
                if (!devices.Any(device => device.Name == name))
                    devices.Add(new DkDevice(name, null));
            }
        }

        qemu.AddRange(DkDevices.Arguments(devices, machine.Iommu != null));
        if (qemu.Count != 0)
            arguments.AddRange(["--", .. qemu]);
        return new DkPlan("build/run.sh", arguments, new Dictionary<string, string>());

        void Port(string option, int? port)
        {
            if (port is { } number)
                arguments.AddRange([option, number.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }
    }

    /// <summary>
    /// Where a program with its debug information may be: from <c>dk package</c>, which is called as its project is, and from <c>dk image</c>. A driver's name is its
    /// project's with a dash for each other character.
    /// </summary>
    public static IReadOnlyList<string> ProgramFiles(string root, string arch, string name)
    {
        var packaged = Path.Combine(root, "out", arch, "packaged", "symbols");
        List<string> files = Directory.Exists(packaged)
            ? [.. Directory.EnumerateFiles(packaged).Where(file => Plain(Path.GetFileName(file)) == Plain(name))] : [];
        files.Add(Path.Combine(root, "out", arch, "symbols", name));
        return files;
    }

    /// <summary>Every program with its debug information that build.sh, dk image and dk package left.</summary>
    public static IEnumerable<string> EveryProgramFile(string root) =>
        Arches.SelectMany(arch => new[] { Path.Combine(root, "out", arch, "symbols"), Path.Combine(root, "out", arch, "packaged", "symbols") })
            .Where(Directory.Exists).SelectMany(Directory.EnumerateFiles);

    private static string Plain(string name) => NotPlain().Replace(name.ToLowerInvariant(), "-");

    /// <summary>GDB's commands before it has a program: how it shows C# values and, from outside (#205), which program it is to find in the machine.</summary>
    public static IReadOnlyList<string> Setup(string scripts, string? outsideName, string program, bool endsMachine)
    {
        List<string> lines = ["source " + Path.Combine(scripts, "dotos.py")];
        if (outsideName != null)
            lines.AddRange(["source " + Path.Combine(scripts, "programs.py"), $"dotos-program {outsideName} \"{program.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\""]);
        if (endsMachine)
            lines.Add("dotos-end-machine");
        return lines;
    }

    /// <summary>
    /// GDB for <c>dk debug</c>, on an app that is attached already. An editor, which asks for one of GDB's machine interfaces, connects GDB itself.
    /// </summary>
    public static IReadOnlyList<string> Gdb(string file, IReadOnlyList<string> setup, int port, IReadOnlyList<string> extra)
    {
        List<string> arguments = ["-q", .. setup.SelectMany(line => new[] { "-iex", line }), file];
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

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotPlain();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex ScenarioPattern();
}
