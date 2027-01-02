using System.Text.Json;
using System.Text.Json.Nodes;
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
        foreach (var (template, name, tasks) in new[] { ("dk-app", "One", 12), ("dk-gui-app", "Two", 11), ("dk-driver", "Three", 12), ("dk-subsystem", "Four", 5), ("dk-library", "Five", 2) })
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

    /// <summary>
    /// From a new project to a breakpoint (#204), as an editor goes there: the tasks of <c>launch.json</c> with the commands that they have, then GDB's debug adapter as the
    /// extension starts it. Then once more with changed source, in the same boot.
    /// </summary>
    [Fact]
    public async Task AnAppIsDebuggedWithOneStart()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, feed, work, hive, environment) = await PackAsync(token);
        environment["DOTOS_ROOT"] = RepositoryLayout.RepositoryRoot;
        await Succeed("dotnet", ["new", "dk-app", "-n", "Stepper", "--Feed", feed, "--debug:custom-hive", hive], work, environment);
        var directory = Path.Combine(work, "Stepper");
        using var launch = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".vscode", "launch.json"), token));
        using var tasks = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".vscode", "tasks.json"), token));
        var all = tasks.RootElement.GetProperty("tasks").EnumerateArray().ToDictionary(task => task.GetProperty("label").GetString()!);
        var configurations = launch.RootElement.GetProperty("configurations").EnumerateArray().ToList();
        Assert.Equal(["dotos-app", "cppdbg"], configurations.Select(each => each.GetProperty("type").GetString()));
        using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".vscode", "settings.json"), token));
        Assert.Equal("x64", settings.RootElement.GetProperty("dotos.arch").GetString());
        var before = new List<string>();
        AddInOrder(configurations[0].GetProperty("preLaunchTask").GetString()!);
        Assert.Equal(["dotOS: run for debugging", "dotOS: package for debugging", "dotOS: deploy for debugging", "dotOS: start for debugging"], before.Where(label => label != "dotOS: restore dk"));
        Assert.Equal(configurations[0].GetProperty("preLaunchTask").GetString(), configurations[1].GetProperty("preLaunchTask").GetString());
        var program = Path.Combine(directory, "Stepper", "bin", "debugging", "stepper");
        Assert.All(configurations, each => Assert.Equal(program, each.GetProperty("program").GetString()!.Replace("${workspaceFolder}", directory, StringComparison.Ordinal)));
        await RunTask(all["dotOS: restore dk"], directory, environment);

        var source = Path.Combine(directory, "Stepper", "Program.cs");
        var original = await File.ReadAllTextAsync(source, token);
        foreach (var arch in new[] { "x64", "arm64", "riscv64" })
        {
            await File.WriteAllTextAsync(source, original, token);
            await DebugTwice(arch);
        }

        void AddInOrder(string label)
        {
            if (all[label].TryGetProperty("dependsOn", out var needed))
            {
                foreach (var each in needed.EnumerateArray())
                    AddInOrder(each.GetString()!);
            }

            if (!before.Contains(label))
                before.Add(label);
        }

        async Task DebugTwice(string arch)
        {
            _ = RepositoryLayout.KernelImage(arch);
            var (deployPort, debugPort) = (DebugTests.FreeLoopbackPort(), DebugTests.FreeLoopbackPort());
            await using var qemu = Qemu.StartTestImage(arch, scenario: "shell", interactive: true, deployPort: deployPort, debugPort: debugPort);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user deploy: listening on dotos.deploy");
            await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");

            // The machine that is there is taken; then the owner is asked for each of the two lines.
            var run = await Command("dotOS: run for debugging");
            Assert.True(run.ExitCode == 0 && run.StandardOutput.Contains("a machine runs already", StringComparison.Ordinal), run.Transcript);
            await Done("dotOS: package for debugging");
            await Answered("install and replace apps", Done("dotOS: deploy for debugging"));
            await Answered("start, read, change and stop apps", Done("dotOS: start for debugging"));

            // Nothing of it has run, so the first line can still be stopped at. Then it goes on without a debugger.
            await shell.SeeAsync("user process: debugger opened app stepper");
            Assert.Equal(0, qemu.CountLines("user stepper: hello"));
            await Debug(arch, LineOf("Debug.Print(Greeting.For(args));"), isToEnd: false);
            await shell.SeeAsync("user stepper: hello, through Name");

            await File.WriteAllTextAsync(source, original.Replace("            Debug.Print(Greeting.For(args));", "            var changed = args.Length + 41;\n            Debug.Print(\"now \" + changed.ToString());", StringComparison.Ordinal), token);
            await Done("dotOS: package for debugging");
            await Done("dotOS: deploy for debugging");
            await Done("dotOS: start for debugging");
            await Debug(arch, LineOf("Debug.Print(\"now \""), isToEnd: true, ("changed", "41"));
            await shell.AskAsync("run stepper", "user stepper: now 41");
            Assert.Equal(1, qemu.CountLines("user stepper: now 41"));
            Assert.DoesNotContain("panic: ", qemu.OutputSoFar);

            async Task Answered(string question, Task doing)
            {
                // The question ends no line, so it is seen only after the answer; and for its first second it takes none.
                while (await Task.WhenAny(doing, Task.Delay(TimeSpan.FromSeconds(5), token)) != doing)
                    await qemu.WriteInputAsync("y\r");
                await doing;
                Assert.Contains(question, qemu.OutputSoFar, StringComparison.Ordinal);
            }

            async Task Done(string label)
            {
                var result = await Command(label);
                Assert.True(result.ExitCode == 0, $"{arch}: {label} failed.\n{result.Transcript}\n{qemu.OutputSoFar}");
            }

            Task<ProcessResult> Command(string label)
            {
                var arguments = all[label].GetProperty("args").EnumerateArray().Select(each => each.GetString()!.Replace("${config:dotos.arch}", arch, StringComparison.Ordinal)).ToList();
                // Ports of this machine's own, since other tests run beside this one.
                arguments = [.. arguments.Select(each => each == "4445" ? $"{deployPort}" : each == "4446" ? $"{debugPort}" : each)];
                if (arguments[1] is "deploy" or "debug")
                    arguments.AddRange(["--port", $"{(arguments[1] == "deploy" ? deployPort : debugPort)}"]);
                return Run(all[label].GetProperty("command").GetString()!, [.. arguments], directory, environment);
            }

            async Task Debug(string on, int line, bool isToEnd, params (string Name, string Value)[] locals)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromMinutes(2));
                await using var editor = DapClient.Start("gdb-multiarch", ["-q", "-nx", "-ix", Path.Combine(Path.GetDirectoryName(program)!, "setup.gdb"), "-i", "dap"], directory);
                await editor.RequestAsync("initialize", new JsonObject { ["adapterID"] = "dotos-app", ["linesStartAt1"] = true, ["pathFormat"] = "path" }, limit.Token);
                var attached = await editor.SendAsync("attach", new JsonObject { ["program"] = program, ["target"] = $"127.0.0.1:{debugPort}" }, limit.Token);
                await editor.EventAsync("initialized", limit.Token);
                await editor.RequestAsync("setBreakpoints", new JsonObject
                {
                    ["source"] = new JsonObject { ["path"] = source }, ["breakpoints"] = new JsonArray(new JsonObject { ["line"] = line }),
                }, limit.Token);
                await editor.RequestAsync("configurationDone", null, limit.Token);
                await editor.AnswerAsync(attached, limit.Token);
                // At its first instruction, where the extension goes on.
                var stopped = await editor.EventAsync("stopped", limit.Token);
                await editor.RequestAsync("continue", new JsonObject { ["threadId"] = (int)stopped!["threadId"]! }, limit.Token);
                stopped = await editor.EventAsync("stopped", limit.Token);
                Assert.True((string?)stopped!["reason"] == "breakpoint", $"{on}: {stopped}\n{editor.Transcript}");
                var trace = await editor.RequestAsync("stackTrace", new JsonObject { ["threadId"] = (int)stopped["threadId"]!, ["levels"] = 1 }, limit.Token);
                var frame = trace!["stackFrames"]![0]!;
                Assert.True((int?)frame["line"] == line && (string?)frame["source"]!["path"] == source, $"{on}: it did not stop at {source}:{line}.\n{editor.Transcript}");
                var scopes = await editor.RequestAsync("scopes", new JsonObject { ["frameId"] = (int)frame["id"]! }, limit.Token);
                var values = new Dictionary<string, string?>();
                foreach (var scope in scopes!["scopes"]!.AsArray().Where(each => (string?)each!["name"] is "Arguments" or "Locals"))
                {
                    var variables = await editor.RequestAsync("variables", new JsonObject { ["variablesReference"] = (int)scope!["variablesReference"]! }, limit.Token);
                    foreach (var each in variables!["variables"]!.AsArray())
                        values[(string)each!["name"]!] = (string?)each["value"];
                }

                Assert.True(values.ContainsKey("args") && locals.All(local => values.GetValueOrDefault(local.Name) == local.Value), $"{on}: {string.Join(", ", values)}\n{editor.Transcript}");
                await editor.SendAsync("disconnect", new JsonObject { ["terminateDebuggee"] = isToEnd }, limit.Token);
                Assert.True(await editor.EndsAsync(limit.Token), editor.Transcript);
            }
        }

        int LineOf(string text) => Array.FindIndex(File.ReadAllLines(source), each => each.Contains(text, StringComparison.Ordinal)) + 1;
    }

    /// <summary>
    /// A driver from a new project to a breakpoint (#205), in the same way: its tasks, with the machine that they start, and GDB's debug adapter. Then it is deployed again
    /// while it is debugged, and stops once more. The machine ends with the debugger.
    /// </summary>
    [Fact]
    public async Task ADriverIsDebuggedWithOneStart()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, feed, work, hive, environment) = await PackAsync(token);
        environment["DOTOS_ROOT"] = RepositoryLayout.RepositoryRoot;
        await Succeed("dotnet", ["new", "dk-driver", "-n", "Sample.Driver", "--Feed", feed, "--debug:custom-hive", hive], work, environment);
        var directory = Path.Combine(work, "Sample.Driver");
        var prepared = Path.Combine(directory, "Sample.Driver", "bin", "debugging");
        using var launch = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".vscode", "launch.json"), token));
        using var tasks = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, ".vscode", "tasks.json"), token));
        var all = tasks.RootElement.GetProperty("tasks").EnumerateArray().ToDictionary(task => task.GetProperty("label").GetString()!);
        foreach (var configuration in launch.RootElement.GetProperty("configurations").EnumerateArray())
        {
            Assert.Equal(Path.Combine(prepared, "kernel.elf"), configuration.GetProperty("program").GetString()!.Replace("${workspaceFolder}", directory, StringComparison.Ordinal));
            Assert.Equal("dotOS: start for debugging", configuration.GetProperty("preLaunchTask").GetString());
        }

        await RunTask(all["dotOS: restore dk"], directory, environment);
        var source = Path.Combine(directory, "Sample.Driver", "Program.cs");
        var line = Array.FindIndex(await File.ReadAllLinesAsync(source, token), each => each.Contains("DriverHost.Run(", StringComparison.Ordinal)) + 1;
        foreach (var arch in new[] { "x64", "arm64", "riscv64" })
            await Debug(arch);

        async Task Debug(string arch)
        {
            _ = RepositoryLayout.KernelImage(arch);
            var (deployPort, gdbPort) = (DebugTests.FreeLoopbackPort(), DebugTests.FreeLoopbackPort());
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromMinutes(4));
            await Succeed("dotnet", Arguments("dotOS: package for debugging"), directory, environment);
            // Without the window: nobody is there to see it.
            await using var machine = ExternalProcess.Start("dotnet", Arguments("dotOS: run for debugging").Where(each => each != "--window"), directory, keepStandardInputOpen: true, environment);
            Assert.True(await machine.WaitForLineAsync(End("dotOS: run for debugging"), TimeSpan.FromSeconds(30), limit.Token), machine.OutputSoFar);
            await using var deploying = ExternalProcess.Start("dotnet", Arguments("dotOS: deploy for debugging"), directory, environment: environment);
            Assert.True(await deploying.WaitForLineAsync(End("dotOS: deploy for debugging"), TimeSpan.FromSeconds(30), limit.Token), deploying.OutputSoFar);
            await Succeed("dotnet", Arguments("dotOS: start for debugging"), directory, environment);

            await using var editor = DapClient.Start("gdb-multiarch", ["-q", "-nx", "-ix", Path.Combine(prepared, "setup.gdb"), "-i", "dap"], directory);
            await editor.RequestAsync("initialize", new JsonObject { ["adapterID"] = "dotos-app", ["linesStartAt1"] = true, ["pathFormat"] = "path" }, limit.Token);
            var attached = await editor.SendAsync("attach", new JsonObject { ["program"] = Path.Combine(prepared, "kernel.elf"), ["target"] = $"127.0.0.1:{gdbPort}" }, limit.Token);
            await editor.EventAsync("initialized", limit.Token);
            await editor.RequestAsync("setBreakpoints", new JsonObject
            {
                ["source"] = new JsonObject { ["path"] = source }, ["breakpoints"] = new JsonArray(new JsonObject { ["line"] = line }),
            }, limit.Token);
            await editor.RequestAsync("configurationDone", null, limit.Token);
            await editor.AnswerAsync(attached, limit.Token);
            // Where QEMU waits, where the extension goes on.
            var stopped = await editor.EventAsync("stopped", limit.Token);
            await GoOn();
            var stopping = editor.EventAsync("stopped", limit.Token);
            // The question ends no line, and takes no answer for its first second.
            while (await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromSeconds(5), token)) != stopping)
                await machine.WriteInputAsync("y\r");
            Assert.True(stopping.IsCompletedSuccessfully, $"{arch}: {line} of {source} was not reached.\n{editor.Transcript}\n{deploying.OutputSoFar}\n{machine.OutputSoFar}");
            stopped = await stopping;
            await AssertInMain();

            await GoOn();
            Assert.Equal(0, (await deploying.WaitAsync(TimeSpan.FromMinutes(1), limit.Token)).ExitCode);
            Assert.True(await machine.WaitForLineAsync("user sample-driver: drives device .*", TimeSpan.FromMinutes(1), limit.Token), $"{arch}: the driver did not go on.\n{editor.Transcript}\n{machine.OutputSoFar}");
            var again = Run("dotnet", Arguments("dotOS: deploy for debugging"), directory, environment);
            stopped = await editor.EventAsync("stopped", limit.Token);
            await AssertInMain();
            await GoOn();
            Assert.Equal(0, (await again).ExitCode);

            await editor.SendAsync("disconnect", new JsonObject { ["terminateDebuggee"] = false }, limit.Token);
            Assert.True(await editor.EndsAsync(limit.Token), editor.Transcript);
            var ended = await machine.WaitAsync(TimeSpan.FromSeconds(30), limit.Token);
            Assert.True(!ended.TimedOut && !ended.StandardOutput.Contains("panic: ", StringComparison.Ordinal), $"{arch}: the machine goes on, or panicked.\n{ended.Transcript}");

            Task GoOn() => editor.RequestAsync("continue", new JsonObject { ["threadId"] = (int)stopped!["threadId"]! }, limit.Token);

            async Task AssertInMain()
            {
                Assert.True((string?)stopped!["reason"] == "breakpoint", $"{arch}: {stopped}\n{editor.Transcript}");
                var trace = await editor.RequestAsync("stackTrace", new JsonObject { ["threadId"] = (int)stopped["threadId"]!, ["levels"] = 1 }, limit.Token);
                var frame = trace!["stackFrames"]![0]!;
                Assert.True((int?)frame["line"] == line && (string?)frame["source"]!["path"] == source, $"{arch}: it did not stop at {source}:{line}.\n{editor.Transcript}");
            }

            string[] Arguments(string label)
            {
                List<string> arguments =
                [
                    .. all[label].GetProperty("args").EnumerateArray().Select(each => each.GetString()!.Replace("${config:dotos.arch}", arch, StringComparison.Ordinal))
                        .Select(each => each == "4445" ? $"{deployPort}" : each == "1234" ? $"{gdbPort}" : each),
                ];
                if (arguments[1] == "deploy")
                    arguments.AddRange(["--port", $"{deployPort}"]);
                return [.. arguments];
            }

            string End(string label) => $".*({all[label].GetProperty("problemMatcher").GetProperty("background").GetProperty("endsPattern").GetString()}).*";
        }
    }

    // As the editor would, but for starting a machine and building the whole system. They are in the order of what they need.
    private static async Task RunTask(JsonElement task, string directory, Dictionary<string, string> environment)
    {
        var arguments = task.GetProperty("args").EnumerateArray().Select(each => each.GetString()!.Replace("${input:arch}", "x64", StringComparison.Ordinal).Replace("${config:dotos.arch}", "x64", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(arguments, argument => argument.Contains("${", StringComparison.Ordinal));
        var verb = arguments[0] == "dk" ? arguments[1] : "";
        if (verb is "run" or "image")
            arguments.Insert(1, "--print");
        // That one goes on for a minute without a machine.
        arguments.Remove("--wait");
        var result = await Run(task.GetProperty("command").GetString()!, [.. arguments], directory, environment);
        if (verb == "deploy")
            Assert.Contains("refused", result.StandardError, StringComparison.OrdinalIgnoreCase);
        else if (verb == "debug" && arguments.Contains("--outside"))
            Assert.True(result.ExitCode == 0 && File.Exists(Path.Combine(directory, arguments[^1], "setup.gdb")), result.Transcript);
        else if (verb == "debug")
            Assert.Contains("no machine has its debug line", result.StandardError, StringComparison.Ordinal);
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

    /// <summary>
    /// <c>dk test</c> (#208): the system tests of both templates as they come, and then an app's with one that fails, one that crashes and one that never ends, each in a
    /// machine of its own.
    /// </summary>
    [Fact]
    public async Task AProjectsOwnTestsRunInAMachine()
    {
        var token = TestContext.Current.CancellationToken;
        var (_, _, work, hive, environment) = await PackAsync(token);
        await Succeed("dotnet", ["new", "dk-app", "-n", "Hello", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-driver", "-n", "Sample.Driver", "--debug:custom-hive", hive], work, environment);
        string[] arches = ["x64", "arm64", "riscv64"];
        foreach (var arch in arches)
        {
            var app = await Test(0, "Hello/Hello.SystemTests", "--arch", arch);
            Assert.Contains("dk: passed: a registered greeter answers", app.StandardOutput, StringComparison.Ordinal);
            Assert.Contains("dk: 2 passed, 0 failed", app.StandardOutput, StringComparison.Ordinal);
            Assert.DoesNotContain("the machine's output", app.StandardOutput, StringComparison.Ordinal);
            var driver = await Test(0, "Sample.Driver/Sample.Driver.SystemTests", "--arch", arch, "--devices", "edu");
            Assert.Contains("dk: 3 passed, 0 failed", driver.StandardOutput, StringComparison.Ordinal);
        }

        // The app itself beside its tests, which it has ended before.
        await Test(0, "Hello/Hello.SystemTests", "--arch", "x64", "--with", "Hello/Hello");

        var source = Path.Combine(work, "Hello", "Hello.SystemTests", "Program.cs");
        var right = await File.ReadAllTextAsync(source, token);
        foreach (var (code, test, said, limit) in new[]
        {
            (1, "TestRun.Check(false, \"it is so\")", "dk: failed: another: it is so", "240"),
            (3, "{ string nothing = null; nothing.ToString(); }", "dk: hello.systemtests crashed", "240"),
            (5, "{ while (true) Thread.Sleep(1000); }", "dk: hello.systemtests did not finish in 100 seconds", "100"),
        })
        {
            await File.WriteAllTextAsync(source, right.Replace("return tests.Finish();", $"tests.Run(\"another\", () => {test});\n            return tests.Finish();", StringComparison.Ordinal), token);
            foreach (var arch in arches)
            {
                var result = await Test(code, "Hello/Hello.SystemTests", "--arch", arch, "--timeout", limit);
                Assert.Contains(said, result.StandardOutput, StringComparison.Ordinal);
                Assert.Contains("user hello.systemtests: test passed: a registered greeter answers", result.StandardOutput, StringComparison.Ordinal);
            }
        }

        async Task<ProcessResult> Test(int code, params string[] arguments)
        {
            var result = await Run("dotnet", [DkTool, "--root", RepositoryLayout.RepositoryRoot, "test", .. arguments], work, environment);
            Assert.True(result.ExitCode == code, $"{string.Join(' ', arguments)} gave {result.ExitCode}, not {code}.\n{result.Transcript}");
            return result;
        }
    }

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
