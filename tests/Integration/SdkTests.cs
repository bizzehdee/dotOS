using System.Text.Json;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The SDK (#47) as someone outside the tree uses it: the packages packed at a version of their own into a scratch
/// package source, restored into a scratch NuGet cache (the machine's own cache is read, never written), the templates
/// installed into a scratch template store, and every template created, built and tested; then the dk tool installed as a
/// local tool. Nothing here needs the network: every other package comes from the machine's NuGet cache.
/// </summary>
public sealed class SdkTests : IDisposable
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(10);
    private readonly string _scratch = Directory.CreateTempSubdirectory("dk-sdk-").FullName;

    [Fact]
    public async Task TemplatesBuildSafeCodeAndPassTheirHostTestsAndDkRuns()
    {
        var token = TestContext.Current.CancellationToken;
        var (version, feed, work, hive, environment) = await PackAsync(token);
        await Succeed("dotnet", ["new", "dk-app", "-n", "Hello", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-library", "-n", "Greetings", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-driver", "-n", "Sample.Driver", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-subsystem", "-n", "Tally", "--debug:custom-hive", hive], work, environment);
        Assert.Contains(version, await File.ReadAllTextAsync(Path.Combine(work, "Hello", "global.json"), token));

        // A driver's name in its manifest is lower case, digits and dashes, made from the project's.
        Assert.Contains("[Driver(\"sample-driver\"", await File.ReadAllTextAsync(Path.Combine(work, "Sample.Driver", "Sample.Driver", "Program.cs"), token));

        // The crypto library (#108) in a program and in its host tests.
        await File.WriteAllTextAsync(Path.Combine(work, "Hello", "Hello", "Seal.cs"), """
            using System;
            using DotOS.Crypto;

            namespace Hello
            {
                public static class Seal
                {
                    public static bool IsWhole(byte[] key, byte[] data) => HmacSha512.Verifies(key, data, HmacSha512.Tag(key, data)) && Sha256.Hash(data).Length == 32;

                    public static bool IsSigned(string pem, byte[] data, byte[] signature) => P384PublicKey.FromPem(pem) is { } key && key.Verifies(data, signature);
                }
            }
            """, token);
        await File.WriteAllTextAsync(Path.Combine(work, "Hello", "Hello.Tests", "SealTests.cs"), """
            using System.Security.Cryptography;
            using Xunit;

            namespace Hello.Tests;

            public sealed class SealTests
            {
                [Fact]
                public void TagsAndSignaturesAreChecked()
                {
                    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
                    byte[] data = [1, 2, 3];
                    var signature = key.SignData(data, HashAlgorithmName.SHA384);
                    Assert.True(Seal.IsWhole([4, 5], data));
                    Assert.True(Seal.IsSigned(key.ExportSubjectPublicKeyInfoPem(), data, signature));
                    Assert.False(Seal.IsSigned(key.ExportSubjectPublicKeyInfoPem(), [1, 2], signature));
                }
            }
            """, token);

        foreach (var (solution, project) in new[] { ("Hello", "Hello"), ("Greetings", "Greetings"), ("Sample.Driver", "Sample.Driver"), ("Tally", "Tally") })
        {
            var directory = Path.Combine(work, solution);
            await Succeed("dotnet", ["build", project, "-c", "Release"], directory, environment);
            AssertSafe(Path.Combine(directory, project, "bin", "Release", "net11.0", project + ".dll"));
            await Succeed("dotnet", ["test", "--project", project + ".Tests"], directory, environment);
        }

        // A project cannot turn unsafe code back on: the SDK sets AllowUnsafeBlocks after the project body.
        var hello = Path.Combine(work, "Hello", "Hello");
        await File.WriteAllTextAsync(Path.Combine(hello, "Peek.cs"), "namespace Hello { public static class Peek { public static unsafe int At(int* p) => *p; } }", token);
        var csproj = Path.Combine(hello, "Hello.csproj");
        await File.WriteAllTextAsync(csproj, (await File.ReadAllTextAsync(csproj, token)).Replace("</DotOSKind>", "</DotOSKind><AllowUnsafeBlocks>true</AllowUnsafeBlocks>"), token);
        var unsafeBuild = await Run("dotnet", ["build", "Hello"], Path.Combine(work, "Hello"), environment);
        Assert.NotEqual(0, unsafeBuild.ExitCode);
        Assert.Contains("CS0227", unsafeBuild.StandardOutput);
        File.Delete(Path.Combine(hello, "Peek.cs"));

        // What the system would refuse in the app's manifest (#201), and a name that says nothing to anybody, each at its line.
        var right = (await File.ReadAllTextAsync(csproj, token)).Replace("<AllowUnsafeBlocks>true</AllowUnsafeBlocks>", "", StringComparison.Ordinal);
        await File.WriteAllTextAsync(csproj, right.Replace("</DotOSKind>", "</DotOSKind>\n<DotOSListen>tcp/80</DotOSListen>\n<DotOSMemoryMB>32</DotOSMemoryMB>", StringComparison.Ordinal), token);
        var at = right.Split("</DotOSKind>")[0].Split('\n').Length;
        var wrong = await Run("dotnet", ["build", "Hello"], Path.Combine(work, "Hello"), environment);
        Assert.NotEqual(0, wrong.ExitCode);
        Assert.Contains($"Hello.csproj({at + 1},2): error DK3003: DotOSListen: 'listen' needs 'network'", wrong.StandardOutput, StringComparison.Ordinal);
        Assert.Contains($"Hello.csproj({at + 2},2): error DK3010: 'DotOSMemoryMB'", wrong.StandardOutput, StringComparison.Ordinal);

        // Lists and settings on several lines; characters that have a meaning to MSBuild stay as they are.
        await File.WriteAllTextAsync(csproj, right.Replace("</DotOSKind>", """
            </DotOSKind>
            <DotOSNetwork>
              machine,
              local
            </DotOSNetwork>
            <DotOSSettings>
              config.greeting = string it's "50%" &lt;what?*&gt;;
              config.count = int 3
            </DotOSSettings>
            """, StringComparison.Ordinal), token);
        await Succeed("dotnet", ["build", "Hello", "-c", "Release"], Path.Combine(work, "Hello"), environment);
        Assert.Equal(["network = machine, local", "config.greeting = string it's \"50%\" <what?*>", "config.count = int 3"],
            (await File.ReadAllLinesAsync(Path.Combine(hello, "bin", "Release", "net11.0", "Hello.manifest"), token)).Select(line => line.Trim()).Where(line => !line.StartsWith("services", StringComparison.Ordinal)));
        await File.WriteAllTextAsync(csproj, right, token);

        await Succeed("dotnet", ["new", "tool-manifest"], work, environment);
        await Succeed("dotnet", ["tool", "install", "DotOS.Dk", "--version", version, "--add-source", feed], work, environment);
        var print = await Succeed("dotnet", ["dk", "--root", RepositoryLayout.RepositoryRoot, "--print", "image", "--arch", "x64", "--app", "Hello/Hello"], work, environment);
        Assert.Equal($"DK_APPS=Hello={hello} build/build.sh --arch x64", print.StandardOutput.Trim());
        var refused = await Run("dotnet", ["dk", "--root", RepositoryLayout.RepositoryRoot, "run", "--arch", "mips"], work, environment);
        Assert.Equal(2, refused.ExitCode);
    }

    /// <summary>
    /// <c>dk package</c> (#198): an app and a driver from the templates, each packed for every architecture, and deployed into a running machine. Nothing of the
    /// system is built for that, and nothing at all the second time.
    /// </summary>
    [Fact]
    public async Task AnAppAndADriverArePackedAndDeployed()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, _, work, hive, environment) = await PackAsync(token);
        await Succeed("dotnet", ["new", "dk-app", "-n", "Hello", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-driver", "-n", "Sample.Driver", "--debug:custom-hive", hive], work, environment);
        var before = SystemFiles();
        Assert.NotEmpty(before);

        var app = Path.Combine(_scratch, "hello.dkpkg");
        var first = await Dk(["package", "Hello/Hello", "--output", app], work, environment);
        var driver = await Dk(["package", "Sample.Driver/Sample.Driver"], work, environment);
        Assert.Equal(before, SystemFiles());
        foreach (var output in new[] { first, driver })
        {
            Assert.DoesNotContain("PRIVATE KEY", output.Transcript, StringComparison.Ordinal);
            Assert.DoesNotContain("has not changed", output.Transcript, StringComparison.Ordinal);
        }

        var made = Made("Hello");
        Assert.Equal(6, made.Count);
        var second = await Dk(["package", "Hello/Hello", "--version", "1.1.0", "--output", app + ".newer"], work, environment);
        Assert.Equal(3, second.StandardOutput.Split("Hello has not changed").Length - 1);
        Assert.Equal(made, Made("Hello"));

        // A change is seen, for the one architecture that was asked for.
        await File.AppendAllTextAsync(Path.Combine(work, "Hello", "Hello", "Greeting.cs"), "namespace Hello { public static class More { public static int One(int n) => n + 1; } }\n", token);
        await Dk(["package", "Hello/Hello", "--arch", "x64", "--output", app + ".x64"], work, environment);
        var changed = Made("Hello").Except(made).Select(each => each.Item1).ToList();
        Assert.Equal(2, changed.Count);
        Assert.All(changed, path => Assert.Contains(Path.Combine("out", "x64"), path, StringComparison.Ordinal));

        var refused = await Run("dotnet", [DkTool, "--root", RepositoryLayout.RepositoryRoot, "package", "Sample.Driver/Sample.Driver", "--version", "2.0.0"], work, environment);
        Assert.NotEqual(0, refused.ExitCode);
        Assert.Contains("version is in its [Driver] attribute", refused.StandardError, StringComparison.Ordinal);

        var driverPackage = Path.Combine(work, "Sample.Driver", "Sample.Driver", "bin", "sample-driver-0.1.0.dkpkg");
        foreach (var arch in new[] { "x64", "arm64", "riscv64" })
            await DeployBoth(arch, app, app + ".newer", driverPackage);
    }

    /// <summary>A debug build (#200): its debug information has a place for every parameter and local variable, and its package says what it is, also once it is installed.</summary>
    [Fact]
    public async Task ADebugBuildKeepsEveryLocalAndSaysWhatItIs()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, _, work, hive, environment) = await PackAsync(token);
        await Succeed("dotnet", ["new", "dk-app", "-n", "Locals", "--debug:custom-hive", hive], work, environment);
        var project = Path.Combine(work, "Locals", "Locals");
        await File.WriteAllTextAsync(Path.Combine(project, "Program.cs"), """
            using DotOS.User.Runtime;

            namespace Locals
            {
                internal static class Program
                {
                    private static int Main()
                    {
            #if DEBUG
                        Debug.Print("sum " + Sample((int)(Clock.MonotonicNanoseconds & 7), "text").ToString());
            #else
                        Debug.Print("another build " + Sample((int)(Clock.MonotonicNanoseconds & 7), "text").ToString());
            #endif
                        return 0;
                    }

                    private static int Sample(int number, string text)
                    {
                        var twice = number * 2;
                        var notUsedLater = twice + 1;
                        var name = text + "!";
                        var items = new int[3];
                        double real = number / 2.0;
                        var sum = notUsedLater;
                        for (var i = 0; i < items.Length; i++)
                        {
                            var square = i * i;
                            items[i] = square + (int)real;
                            sum += items[i];
                        }

                        if (name.Length > 3)
                        {
                            var inner = sum + 1;
                            sum = inner;
                        }

                        return sum;
                    }
                }
            }
            """, token);

        await Dk(["package", "Locals/Locals"], work, environment);
        await Dk(["package", "Locals/Locals", "--configuration", "Debug"], work, environment);
        var debug = Path.Combine(project, "bin", "locals-1.0.0-debug.dkpkg");
        Assert.DoesNotContain("build debug", Header(Path.Combine(project, "bin", "locals-1.0.0.dkpkg")));
        Assert.Contains("build debug", Header(debug));
        string[] all = ["i", "inner", "items", "name", "notUsedLater", "number", "real", "square", "sum", "text", "twice"];
        foreach (var arch in new[] { "x64", "arm64", "riscv64" })
            Assert.Equal(all, await PlacedVariables(Path.Combine(RepositoryLayout.OutDirectory, arch, "packaged", "symbols", "Locals"), "Sample"));

        var (qemu, port) = DeployTests.Start("x64");
        await using var running = qemu;
        var shell = new TypedShell(qemu, "x64");
        await shell.SeeAsync("user deploy: listening on dotos.deploy");
        await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
        var asked = new TaskCompletionSource();
        var deployed = DeployTests.DeployAsync(port, debug, asked);
        await Task.WhenAny(asked.Task, deployed);
        // For its first second a question takes no answer.
        await Task.Delay(TimeSpan.FromSeconds(3), token);
        await qemu.WriteInputAsync("y\r");
        Assert.Equal((true, "installed locals 1.0.0 (debug build)"), await deployed);
        await shell.AskAsync("pkg list", "(dk> )?locals 1\\.0\\.0 \\(debug build\\)");
        await shell.AskAsync("run locals", "user locals: sum \\d+");
    }

    /// <summary><c>dk-gui-app</c> (#202): it builds, its tests pass, and on a screen it answers a click and a key.</summary>
    [Fact]
    public async Task AnAppWithAWindowIsMadeAndUsed()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, _, work, hive, environment) = await PackAsync(token);
        await Succeed("dotnet", ["new", "dk-gui-app", "-n", "Taps", "--debug:custom-hive", hive], work, environment);
        var directory = Path.Combine(work, "Taps");
        var built = await Succeed("dotnet", ["build", "Taps", "-c", "Release"], directory, environment);
        Assert.Contains("0 Warning(s)", built.StandardOutput, StringComparison.Ordinal);
        AssertSafe(Path.Combine(directory, "Taps", "bin", "Release", "net11.0", "Taps.dll"));
        await Succeed("dotnet", ["test", "--project", "Taps.Tests"], directory, environment);
        var package = Path.Combine(_scratch, "taps.dkpkg");
        await Dk(["package", "Taps/Taps", "--output", package], work, environment);
        foreach (var arch in new[] { "x64", "arm64", "riscv64" })
            await UseWindow(arch, package, token);
    }

    // The light theme's accent.
    private static readonly (byte, byte, byte) FocusColour = (0x1F, 0x5F, 0xBF);

    private static async Task UseWindow(string arch, string package, CancellationToken token)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: is there");
        await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
        var asked = new TaskCompletionSource();
        var deployed = DeployTests.DeployAsync(person.Port, package, asked);
        await Task.WhenAny(asked.Task, deployed);
        // For its first second a question takes no answer.
        await Task.Delay(TimeSpan.FromSeconds(3), token);
        await person.Qemu.WriteInputAsync("y\r");
        Assert.Equal((true, "installed taps 1.0.0"), await deployed);

        await shell.AskAsync("run taps", "user taps: is open");
        // The button that has the keyboard is the one thing with a frame of this colour.
        (int X, int Y)? button = null;
        await person.SeeAsync(screen => (button = Find(screen, FocusColour)) != null, "the window with its button");
        var (x, y) = button!.Value;
        var untouched = Picture(await person.LookAsync(), x, y);
        await person.ClickAtAsync(x + 20, y + 12);
        await person.SeeAsync(screen => Picture(screen, x, y) != untouched, "another text after a click");
        await person.PressAsync("r");
        await person.SeeAsync(screen => Picture(screen, x, y) == untouched, "the first text again after a key");
        await person.PressAsync("alt", "f4");
        await shell.SeeAsync("(dk> )?taps ended with status 0");
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
    }

    // The first place from the top with that colour.
    private static (int X, int Y)? Find(Screen screen, (byte, byte, byte) colour)
    {
        for (var y = 0; y < screen.Height; y++)
        {
            for (var x = 0; x < screen.Width; x++)
            {
                if (screen.At(x, y) == colour)
                    return (x, y);
            }
        }

        return null;
    }

    // What is in the line of text above the button, where the pointer is not.
    private static string Picture(Screen screen, int x, int y)
    {
        var hash = new HashCode();
        for (var row = y - 24; row < y - 4; row++)
        {
            for (var column = x - 4; column < x + 200; column++)
                hash.Add(screen.At(column, row));
        }

        return hash.ToHashCode().ToString("X", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The files for VS Code in every template (#203): each task is a program with a list of arguments, works in a new project as it is, and starts only when somebody asks. What others
    /// clone has no path of this machine in it.
    /// </summary>
    [Fact]
    public async Task EveryTemplatesTasksWork()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, feed, work, hive, environment) = await PackAsync(token);
        environment["DOTOS_ROOT"] = RepositoryLayout.RepositoryRoot;
        foreach (var (template, name, tasks) in new[] { ("dk-app", "One", 7), ("dk-gui-app", "Two", 7), ("dk-driver", "Three", 7), ("dk-subsystem", "Four", 5), ("dk-library", "Five", 2) })
        {
            await Succeed("dotnet", ["new", template, "-n", name, "--Feed", feed, "--debug:custom-hive", hive], work, environment);
            var directory = Path.Combine(work, name);
            var ignored = await File.ReadAllLinesAsync(Path.Combine(directory, ".gitignore"), token);
            Assert.Contains("nuget.config", ignored);
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Where(file => Path.GetFileName(file) != "nuget.config"))
            {
                var text = await File.ReadAllTextAsync(file, token);
                Assert.DoesNotContain(RepositoryLayout.RepositoryRoot, text, StringComparison.Ordinal);
                Assert.DoesNotContain("DK_", text, StringComparison.Ordinal);
            }

            using var recommended = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".vscode", "extensions.json"), token));
            Assert.Equal("ms-dotnettools.csharp", recommended.RootElement.GetProperty("recommendations")[0].GetString());
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".vscode", "tasks.json"), token));
            var all = document.RootElement.GetProperty("tasks").EnumerateArray().ToList();
            Assert.Equal(tasks, all.Count);
            var labels = all.Select(task => task.GetProperty("label").GetString()).ToList();
            foreach (var task in all)
            {
                Assert.Equal("process", task.GetProperty("type").GetString());
                Assert.False(task.TryGetProperty("runOptions", out _));
                if (task.TryGetProperty("dependsOn", out var needed))
                    Assert.All(needed.EnumerateArray(), each => Assert.Contains(each.GetString(), labels));
                await RunTask(task, directory, environment);
            }
        }
    }

    // As the editor would, but for starting a machine and building the whole system. They are in the order of what they need.
    private static async Task RunTask(JsonElement task, string directory, Dictionary<string, string> environment)
    {
        var arguments = task.GetProperty("args").EnumerateArray().Select(each => each.GetString()!.Replace("${input:arch}", "x64", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(arguments, argument => argument.Contains("${", StringComparison.Ordinal));
        var verb = arguments[0] == "dk" ? arguments[1] : "";
        if (verb is "run" or "image")
            arguments.Insert(1, "--print");
        var result = await Run(task.GetProperty("command").GetString()!, [.. arguments], directory, environment);
        if (verb == "deploy")
            Assert.Contains("refused", result.StandardError, StringComparison.OrdinalIgnoreCase);
        else
            Assert.True(result.ExitCode == 0, $"{string.Join(' ', arguments)} failed.\n{result.Transcript}");
    }

    // The lines of a package's signed text.
    private static string[] Header(string package)
    {
        var bytes = File.ReadAllBytes(package);
        return System.Text.Encoding.ASCII.GetString(bytes, 12, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8))).Split('\n');
    }

    // The parameters and local variables with a place, of the one method of that name which has code.
    private static async Task<List<string>> PlacedVariables(string program, string method)
    {
        var dump = (await Succeed("llvm-dwarfdump", ["--debug-info", "--name=" + method, "--show-children", program], RepositoryLayout.RepositoryRoot, [])).StandardOutput;
        var entries = System.Text.RegularExpressions.Regex.Split(dump, "\n(?=0x[0-9a-f]+:)");
        return
        [
            .. entries.Where(entry => (entry.Contains("DW_TAG_variable", StringComparison.Ordinal) || entry.Contains("DW_TAG_formal_parameter", StringComparison.Ordinal))
                    && entry.Contains("DW_AT_location", StringComparison.Ordinal))
                .Select(entry => System.Text.RegularExpressions.Regex.Match(entry, "DW_AT_name\\s+\\(\"([^\"]+)\"").Groups[1].Value).Distinct().Order(StringComparer.Ordinal),
        ];
    }

    private static async Task DeployBoth(string arch, string app, string newer, string driver)
    {
        var (qemu, port) = DeployTests.Start(arch);
        await using var running = qemu;
        var shell = new TypedShell(qemu, arch);
        await shell.SeeAsync("user init: the system is up");
        await shell.SeeAsync("user deploy: listening on dotos.deploy");
        await shell.SeeAsync("user device: the drivers on the disk are known");
        await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
        var asked = new TaskCompletionSource();
        var first = DeployTests.DeployAsync(port, app, asked);
        await Task.WhenAny(asked.Task, first);
        // For its first second a question takes no answer.
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await qemu.WriteInputAsync("y\r");
        Assert.Equal((true, "installed hello 1.0.0"), await first);
        await shell.AskAsync("run hello", "user hello: .*through Name.*");
        Assert.Equal((true, "installed hello 1.1.0"), await DeployTests.DeployAsync(port, newer));
        Assert.Equal((true, "installed sample-driver 0.1.0"), await DeployTests.DeployAsync(port, driver));
        await shell.AskAsync("drv list", "(dk> )?sample-driver 0.1.0 .*");
        Assert.DoesNotContain("panic: ", qemu.OutputSoFar);
    }

    private static string DkTool => Path.Combine(RepositoryLayout.RepositoryRoot, "tools", "Dk", "bin", "Release", "net11.0", "dk.dll");

    private static Task<ProcessResult> Dk(string[] arguments, string directory, Dictionary<string, string> environment) =>
        Succeed("dotnet", [DkTool, "--root", RepositoryLayout.RepositoryRoot, .. arguments], directory, environment);

    // The kernels, the programs of the system and the images, with when each was written.
    private static List<(string, DateTime)> SystemFiles() =>
    [
        .. new[] { "x64", "arm64", "riscv64" }.SelectMany(arch => Directory.EnumerateFiles(Path.Combine(RepositoryLayout.OutDirectory, arch, "user"))
                .Append(Path.Combine(RepositoryLayout.OutDirectory, arch, "kernel.elf")).Append(Path.Combine(RepositoryLayout.OutDirectory, arch, "initrd.tar")))
            .Append(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")).Order(StringComparer.Ordinal).Select(path => (path, File.GetLastWriteTimeUtc(path))),
    ];

    // What was compiled of a program: its object and its image with everything in it, for each architecture.
    private static List<(string, DateTime)> Made(string program) =>
    [
        .. new[] { "x64", "arm64", "riscv64" }.Select(arch => Path.Combine(RepositoryLayout.OutDirectory, arch, "packaged"))
            .SelectMany(packaged => new[] { Path.Combine(packaged, "user", "obj", program + ".o"), Path.Combine(packaged, "symbols", program) })
            .Where(File.Exists).Select(path => (path, File.GetLastWriteTimeUtc(path))),
    ];

    /// <summary>The SDK's packages at a version of their own, and a directory whose projects take them, with the templates in a store of their own.</summary>
    private async Task<(string Version, string Feed, string Work, string Hive, Dictionary<string, string> Environment)> PackAsync(CancellationToken token)
    {
        var version = "0.8.0-test." + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var feed = Path.Combine(_scratch, "feed");
        var work = Directory.CreateDirectory(Path.Combine(_scratch, "work")).FullName;
        var hive = Path.Combine(_scratch, "hive");
        // Only the projects in work have the scratch cache: what dk runs in the checkout uses the machine's.
        var environment = new Dictionary<string, string> { ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_NOLOGO"] = "1" };

        await Succeed(Path.Combine(RepositoryLayout.RepositoryRoot, "build", "pack.sh"), ["--version", version, "--output", feed], RepositoryLayout.RepositoryRoot, environment);
        foreach (var package in new[] { "DotOS.Sdk", "DotOS.Sdk.Testing", "DotOS.Templates", "DotOS.Dk" })
            Assert.True(File.Exists(Path.Combine(feed, $"{package}.{version}.nupkg")), $"{package} was not packed");

        var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } own ? own
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await File.WriteAllTextAsync(Path.Combine(work, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="dotos" value="{feed}" />
                <add key="machine-cache" value="{cache}" />
              </packageSources>
              <config>
                <add key="globalPackagesFolder" value="{Path.Combine(_scratch, "nuget")}" />
              </config>
            </configuration>
            """, token);

        await Succeed("dotnet", ["new", "install", Path.Combine(feed, $"DotOS.Templates.{version}.nupkg"), "--debug:custom-hive", hive], work, environment);
        return (version, feed, work, hive, environment);
    }

    // A built app or library: safe (no UnverifiableCodeAttribute) and compiled against dotOS's assemblies, not the BCL.
    private static void AssertSafe(string assembly)
    {
        using var stream = File.OpenRead(assembly);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var references = metadata.AssemblyReferences.Select(r => metadata.GetString(metadata.GetAssemblyReference(r).Name)).ToHashSet();
        Assert.Contains("DotOS.Corlib", references);
        Assert.DoesNotContain("System.Runtime", references);
        Assert.DoesNotContain("System.Private.CoreLib", references);
        var attributes = metadata.GetCustomAttributes(EntityHandle.ModuleDefinition).Concat(metadata.GetCustomAttributes(EntityHandle.AssemblyDefinition));
        foreach (var handle in attributes)
        {
            var constructor = metadata.GetCustomAttribute(handle).Constructor;
            if (constructor.Kind != HandleKind.MemberReference)
                continue;
            var parent = metadata.GetMemberReference((MemberReferenceHandle)constructor).Parent;
            if (parent.Kind == HandleKind.TypeReference)
                Assert.NotEqual("UnverifiableCodeAttribute", metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name));
        }
    }

    private static Task<ProcessResult> Run(string file, string[] arguments, string directory, Dictionary<string, string> environment) =>
        ExternalProcess.RunAsync(file, arguments, directory, StepTimeout, TestContext.Current.CancellationToken, environment);

    private static async Task<ProcessResult> Succeed(string file, string[] arguments, string directory, Dictionary<string, string> environment)
    {
        var result = await Run(file, arguments, directory, environment);
        Assert.True(result.ExitCode == 0, $"{file} {string.Join(" ", arguments)} failed.\n{result.Transcript}");
        return result;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException)
        {
            // A scratch directory left behind is harmless; the next run makes its own.
        }
    }
}
