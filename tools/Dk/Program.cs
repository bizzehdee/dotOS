using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DotOS.Tools.Dk;

// dk (#47): parses, finds the checkout, resolves each app's name with MSBuild, then runs (or prints) the build script.
if (args.Length == 0 || args is ["-h"] or ["--help"])
{
    Console.WriteLine(DkCommandLine.Usage);
    return args.Length == 0 ? 2 : 0;
}

if (!DkCommandLine.TryParse(args, out var command, out var error))
    return Fail(error);

if (command!.Verb == "deploy")
    return await DeployAsync(command.Package!, command.DeployPort!.Value, command.Wait);

if (command.Verb == "logs")
    return await LogsAsync(command, command.DebugPort!.Value);

if (command.Verb == "symbolize" && command.Program != null)
    return await SymbolizeAsync(command, [command.Program]);

var root = DkCommandLine.FindRoot(command.Root, Environment.GetEnvironmentVariable("DOTOS_ROOT"), Environment.CurrentDirectory,
    directory => File.Exists(Path.Combine(directory, "build", "build.sh")) && Directory.Exists(Path.Combine(directory, "src", "Kernel")));
if (root == null)
    return Fail("no dotOS checkout found: give --root, set DOTOS_ROOT, or run inside one");

if (ScriptHost.Find(ScriptHost.Current, System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64,
    Environment.GetEnvironmentVariable(ScriptHost.BashVariable), File.Exists, out var hostProblem) is not { } host)
    return Fail(hostProblem);
if (host.Directories.Count != 0)
    Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, host.Directories.Append(Environment.GetEnvironmentVariable("PATH"))));

if (command.Verb == "doctor")
    return RunScript(host.Start(Path.Combine(root, "build", "doctor.sh"), [], root));

if (command.Verb == "debug")
    return await DebugAsync(command, root);

if (command.Verb == "symbolize")
    return await SymbolizeAsync(command, DkCommandLine.EveryProgramFile(root));

if (command.Verb == "test")
    return await TestAsync(command, root, host);

DkPlan plan;
using var kept = new KeptDisk();
if (command.Verb == "image")
{
    var apps = new List<(string, string)>();
    foreach (var given in command.AppDirectories)
    {
        var directory = Path.GetFullPath(given);
        if (!Directory.Exists(directory))
            return Fail($"the app directory '{given}' does not exist");
        var name = Property(directory, "AssemblyName", out var msbuildError);
        if (name == null)
            return Fail($"could not read the app's AssemblyName in '{given}': {msbuildError}");
        if (!DkCommandLine.TryCheckApp(name, directory, out error))
            return Fail(error);
        apps.Add((name, directory));
    }

    try
    {
        plan = DkCommandLine.Image(command, apps);
    }
    catch (ArgumentException e)
    {
        return Fail(e.Message);
    }
}
else if (command.Verb == "package")
{
    plan = DkCommandLine.Package(command, Path.GetFullPath);
}
else
{
    var machine = command.Machine!;
    foreach (var file in machine.Devices.Select(device => device.File).Append(machine.Disk).OfType<string>())
    {
        if (Path.GetFullPath(file).Contains(','))
            return Fail($"QEMU takes no comma in the path of '{file}'");
    }

    if (machine.Devices.FirstOrDefault(device => device.File != null && !File.Exists(device.File)) is { } missing)
        return Fail($"there is no file '{missing.File}' for {missing.Name}");
    plan = DkCommandLine.Run(command, Path.GetFullPath, OperatingSystem.IsMacOS() ? "cocoa" : OperatingSystem.IsWindows() ? "sdl" : "gtk");
    if (machine.Disk != null && !command.Print && kept.Open(Path.GetFullPath(machine.Disk), Path.Combine(root, "out", "disk.img"), Say) is { } problem)
        return Fail(problem);
}

if (command.UnlessRunning && !command.Print && new[] { command.DeployPort, command.DebugPort }.OfType<int>().Any(IsInUse))
{
    Console.WriteLine("dk: a machine runs already");
    return 0;
}

if (command.Machine?.GdbPort is { } gdbPort && !command.Print)
    Console.WriteLine($"dk: the machine waits for a debugger on port {gdbPort}");

if (command.Print)
{
    Console.WriteLine(plan.Describe());
    return 0;
}

return RunScript(Script(plan, root, host));

static ProcessStartInfo Script(DkPlan plan, string root, ScriptHost host)
{
    var start = host.Start(Path.Combine(root, plan.Script), plan.Arguments, root);
    foreach (var (key, value) in plan.Environment)
        start.Environment[key] = host.ForScript(value);
    return start;
}

static int RunScript(ProcessStartInfo start)
{
    using var process = Process.Start(start) ?? throw new InvalidOperationException("could not start " + start.FileName);
    process.WaitForExit();
    return process.ExitCode;
}

static void Say(string message) => Console.Error.WriteLine("dk: " + message);

static int Fail(string message)
{
    Console.Error.WriteLine("dk: " + message);
    return 2;
}

static async Task<int> TestAsync(DkCommand command, string root, ScriptHost host)
{
    List<(string Directory, string Kind)> projects = [];
    foreach (var given in command.Tests!.With.Append(command.Project!))
    {
        var directory = Path.GetFullPath(given);
        if (!Directory.Exists(directory))
            return Fail($"there is no directory '{given}'");
        var kind = Property(directory, "DotOSKind", out var problem);
        if (kind is not ("App" or "Driver"))
            return Fail(kind == null ? $"'{given}' has no app or driver: {problem}" : $"'{given}' is no app or driver, but a {kind}");
        projects.Add((directory, kind));
    }

    if (command.Machine!.Devices.FirstOrDefault(device => device.File != null && !File.Exists(device.File)) is { } missing)
        return Fail($"there is no file '{missing.File}' for {missing.Name}");
    var work = Directory.CreateTempSubdirectory("dk-test-").FullName;
    try
    {
        List<TestedPackage> packages = [];
        foreach (var (directory, kind) in projects)
        {
            var file = Path.Combine(work, $"{packages.Count}.dkpkg");
            if (RunScript(Script(DkCommandLine.Package(command with { Project = directory, Output = file }, Path.GetFullPath), root, host)) != 0)
                return Fail($"{directory} was not packed");
            packages.Add(new TestedPackage(file, kind == "Driver"));
        }

        var port = FreePort();
        using var machine = new QemuMachine(Script(DkCommandLine.Run(command with { DeployPort = port }, Path.GetFullPath, ""), root, host), port);
        // The machine is a child of a script, and ends with neither by itself.
        Console.CancelKeyPress += (_, _) => machine.Dispose();
        var tests = new SystemTests(machine, text => Console.WriteLine("dk: " + text));
        var outcome = await tests.RunAsync(packages, command.Tests.Limit);
        if (outcome != TestOutcome.Passed)
        {
            Console.WriteLine("dk: the machine's output:");
            foreach (var line in tests.Output.Split('\n'))
                Console.WriteLine(CrashReports.Plain(line.TrimEnd('\r')));
        }

        return (int)outcome;
    }
    catch (IOException e)
    {
        return Fail(e.Message);
    }
    finally
    {
        Directory.Delete(work, recursive: true);
    }
}

// Somebody else may take it before QEMU does, which then ends at once and says so.
static int FreePort()
{
    using var free = new TcpListener(IPAddress.Loopback, 0);
    free.Start();
    return ((IPEndPoint)free.LocalEndpoint).Port;
}

static async Task<int> LogsAsync(DkCommand command, int port)
{
    // Ctrl+C is how following ends.
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        stop.Cancel();
    };
    try
    {
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, port, stop.Token);
        await using var machine = client.GetStream();
        var problem = await SystemLogReader.ReadAsync(new DebugLine(machine, TimeSpan.FromSeconds(10)), command.Filter!, command.Follow, Console.WriteLine, Say, stop.Token);
        return problem.Length == 0 ? 0 : Fail(problem);
    }
    catch (SocketException)
    {
        return Fail($"no machine has its debug line on port {port}: start one with dk run --debug-port {port}");
    }
    catch (OperationCanceledException)
    {
        return 1;
    }
    catch (IOException e)
    {
        return Fail(e.Message);
    }
}

static async Task<int> SymbolizeAsync(DkCommand command, IEnumerable<string> files)
{
    try
    {
        // The build of each, read once and only when there is a place to name. The same build twice is the same program.
        var builds = new Lazy<Dictionary<string, string>>(() => files.Select(file => (Build: ProgramFile.BuildOf(file), File: file)).Where(each => each.Build != null)
            .DistinctBy(each => each.Build).ToDictionary(each => each.Build!, each => each.File));
        if (command.Program != null && builds.Value.Count == 0)
            return Fail($"'{command.Program}' does not say which build it is, or is no program of dotOS");
        var isRefused = false;
        var reports = new CrashReports(Find, ReadPlace);
        using var file = command.Report is null or "-" ? null : File.OpenText(command.Report);
        await reports.TranslateAsync(file ?? Console.In, Console.Out);
        if (reports.Places == 0)
            return Fail("there is no place in a program to name: a report has one as '+0x1234 of build 0123456789abcdef'");
        return reports.Found == reports.Places ? 0 : 1;

        string? Find(string build)
        {
            if (builds.Value.TryGetValue(build, out var found) || command.Program == null || isRefused)
                return found;
            isRefused = true;
            Say($"'{command.Program}' is build {builds.Value.Keys.Single()}, and the report is of build {build}");
            return null;
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
    {
        return Fail(e is System.ComponentModel.Win32Exception ? "llvm-symbolizer did not start, which comes with LLVM: " + e.Message : e.Message);
    }
}

static IReadOnlyList<SourcePlace> ReadPlace(string file, ulong address)
{
    var start = new ProcessStartInfo("llvm-symbolizer") { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (var argument in (string[])["--output-style=JSON", "--functions=linkage", "--obj=" + file, "0x" + address.ToString("x", System.Globalization.CultureInfo.InvariantCulture)])
        start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var json = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return process.ExitCode == 0 ? CrashReports.Parse(json) : [];
}

// The machine's line is on this computer only (build/run.sh --deploy-port).
static async Task<int> DeployAsync(string file, int port, bool wait)
{
    // For an editor, whose task is then under way.
    if (wait)
        Console.WriteLine("dk: waiting for the machine");
    try
    {
        var package = await File.ReadAllBytesAsync(file);
        using var client = await ConnectAsync(port, wait ? TimeSpan.FromMinutes(1) : TimeSpan.Zero);
        await using var machine = client.GetStream();
        return await Deployer.DeployAsync(machine, package, Console.WriteLine, CancellationToken.None, wait ? TimeSpan.FromSeconds(3) : null) ? 0 : 1;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException or TimeoutException)
    {
        return Fail(e.Message);
    }
}

// QEMU may not listen yet.
static async Task<TcpClient> ConnectAsync(int port, TimeSpan patience)
{
    var since = Stopwatch.StartNew();
    while (true)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port);
            return client;
        }
        catch (SocketException) when (since.Elapsed < patience)
        {
            client.Dispose();
            await Task.Delay(TimeSpan.FromMilliseconds(200));
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}

// To an app in a machine on this computer (build/run.sh --debug-port), then GDB. Standard output is GDB's alone, for an editor at its other end.
static async Task<int> DebugAsync(DkCommand command, string root)
{
    var scripts = Path.Combine(root, "tools", "gdb");
    string[] candidates = ["gdb-multiarch", "gdb"];
    var gdb = candidates.FirstOrDefault(IsOnPath);
    if (gdb == null && command.HandOver == null)
        return Fail("there is no GDB: install gdb-multiarch");
    var port = command.DebugPort!.Value;
    if (command.Outside)
    {
        // Nothing to ask: whoever connects to QEMU is a debugger, and the machine knows of none.
        var kernel = Path.Combine(root, "out", command.Arch!, "kernel.elf");
        var program = (command.Program != null ? [command.Program] : DkCommandLine.ProgramFiles(root, command.Arch!, command.App!)).Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc);
        if (program == null || !File.Exists(kernel))
            return Fail(program == null ? $"there is no program file of {command.App} for {command.Arch}: build it, or give --program" : $"{kernel} is missing: run dk image");
        try
        {
            return command.HandOver == null ? await RunGdbAsync(kernel, DkCommandLine.Setup(scripts, command.App, Path.GetFullPath(program), endsMachine: false))
                : HandOver(command.HandOver, command.App!, program, kernel);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail(e.Message);
        }
    }

    DebuggedApp? app;
    try
    {
        using var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(IPAddress.Loopback, port);
        await using var machine = client.GetStream();
        (app, var problem) = await AppDebugging.AttachAsync(new DebugLine(machine, TimeSpan.FromSeconds(10)), command.App!, command.Start ? command.Arguments ?? "" : null,
            (arch, name) => command.Program != null ? [Path.GetFullPath(command.Program)] : DkCommandLine.ProgramFiles(root, arch, name), text => Console.Error.WriteLine("dk: " + text), CancellationToken.None);
        if (app == null)
            return Fail(problem);
        if (command.HandOver != null)
        {
            Say($"{app.Name} is stopped and waits for a debugger on port {port}");
            return HandOver(command.HandOver, app.Name, app.Program, kernel: null);
        }
    }
    catch (SocketException)
    {
        return Fail($"no machine has its debug line on port {port}: start one with dk run --debug-port {port}");
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        return Fail(e.Message);
    }

    return await RunGdbAsync(app.Program, DkCommandLine.Setup(scripts, null, app.Program, endsMachine: false));

    async Task<int> RunGdbAsync(string file, IReadOnlyList<string> setup)
    {
        var start = new ProcessStartInfo(gdb!) { UseShellExecute = false };
        foreach (var argument in DkCommandLine.Gdb(file, setup, port, command.GdbArguments ?? []))
            start.ArgumentList.Add(argument);
        // Ctrl+C is for GDB, which stops what it debugs.
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    // All that another GDB needs, in one directory, so that an editor's settings name nothing of this computer.
    int HandOver(string directory, string name, string program, string? kernel)
    {
        directory = Directory.CreateDirectory(directory).FullName;
        var own = Path.Combine(directory, name);
        File.Copy(program, own, overwrite: true);
        if (kernel != null)
            File.Copy(kernel, Path.Combine(directory, Path.GetFileName(kernel)), overwrite: true);
        foreach (var script in Directory.EnumerateFiles(scripts, "*.py"))
            File.Copy(script, Path.Combine(directory, Path.GetFileName(script)), overwrite: true);
        File.WriteAllLines(Path.Combine(directory, "setup.gdb"), DkCommandLine.Setup(directory, kernel != null ? name : null, own, endsMachine: kernel != null));
        return 0;
    }
}

// By binding it, since a connection would take the place of a debugger.
static bool IsInUse(int port)
{
    using var probe = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
    try
    {
        probe.Start();
        return false;
    }
    catch (SocketException e) when (e.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied)
    {
        return true;
    }
}

static bool IsOnPath(string program) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
    .Any(directory => File.Exists(Path.Combine(directory, program)) || File.Exists(Path.Combine(directory, program + ".exe")));

// A property of the project, such as its AssemblyName, which build/build.sh uses as the program's name in the initrd.
static string? Property(string directory, string property, out string error)
{
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "msbuild", directory, "-nologo", "-getProperty:" + property })
        start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    error = (errors.Result + output.Result).Trim();
    var name = output.Result.Trim();
    return process.ExitCode == 0 && name.Length > 0 && !name.Contains('\n') ? name : null;
}
