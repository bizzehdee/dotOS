using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DotKernel.Tools.Dk;

// dk (#47): parses, finds the checkout, resolves each app's name with MSBuild, then runs (or prints) the build script.
if (args.Length == 0 || args is ["-h"] or ["--help"])
{
    Console.WriteLine(DkCommandLine.Usage);
    return args.Length == 0 ? 2 : 0;
}

if (!DkCommandLine.TryParse(args, out var command, out var error))
    return Fail(error);

if (command!.Verb == "deploy")
    return await DeployAsync(command.Package!, command.DeployPort!.Value);

var root = DkCommandLine.FindRoot(command.Root, Environment.GetEnvironmentVariable("DOTKERNEL_ROOT"), Environment.CurrentDirectory,
    directory => File.Exists(Path.Combine(directory, "build", "build.sh")) && Directory.Exists(Path.Combine(directory, "src", "Kernel")));
if (root == null)
    return Fail("no DotKernel checkout found: give --root, set DOTKERNEL_ROOT, or run inside one");

DkPlan plan;
if (command.Verb == "image")
{
    var apps = new List<(string, string)>();
    foreach (var given in command.AppDirectories)
    {
        var directory = Path.GetFullPath(given);
        if (!Directory.Exists(directory))
            return Fail($"the app directory '{given}' does not exist");
        var name = AssemblyName(directory, out var msbuildError);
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
else
{
    plan = DkCommandLine.Run(command);
}

if (command.Print)
{
    Console.WriteLine(plan.Describe());
    return 0;
}

var start = new ProcessStartInfo(Path.Combine(root, plan.Script)) { UseShellExecute = false, WorkingDirectory = root };
foreach (var argument in plan.Arguments)
    start.ArgumentList.Add(argument);
foreach (var (key, value) in plan.Environment)
    start.Environment[key] = value;
using (var process = Process.Start(start) ?? throw new InvalidOperationException("could not start " + plan.Script))
{
    process.WaitForExit();
    return process.ExitCode;
}

static int Fail(string message)
{
    Console.Error.WriteLine("dk: " + message);
    return 2;
}

// The machine's line is on this computer only (build/run.sh --deploy-port).
static async Task<int> DeployAsync(string file, int port)
{
    try
    {
        var package = await File.ReadAllBytesAsync(file);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        await using var machine = client.GetStream();
        return await Deployer.DeployAsync(machine, package, Console.WriteLine, CancellationToken.None) ? 0 : 1;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException or TimeoutException)
    {
        return Fail(e.Message);
    }
}

// The project's AssemblyName, which build/build.sh uses as the program's name in the initrd.
static string? AssemblyName(string directory, out string error)
{
    var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "msbuild", directory, "-nologo", "-getProperty:AssemblyName" })
        start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    error = (errors.Result + output.Result).Trim();
    var name = output.Result.Trim();
    return process.ExitCode == 0 && name.Length > 0 && !name.Contains('\n') ? name : null;
}
