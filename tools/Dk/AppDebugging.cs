using System.Globalization;
using System.Text.RegularExpressions;

namespace DotOS.Tools.Dk;

/// <summary>What GDB then needs: the file of the attached program.</summary>
public sealed record DebuggedApp(string Name, string Architecture, string Program);

/// <summary>
/// The way to an app under the debugger (#197): the owner's yes, the app by its name, attached and stopped, and checked against its program file. Whoever
/// connects to the line next finds it so. Either an app or what is wrong, for a person to read; then the app, if it was attached, goes on.
/// </summary>
public static partial class AppDebugging
{
    private const int Samples = 32;
    private const int SampleBytes = 64;
    private static readonly TimeSpan BetweenQuestions = TimeSpan.FromMilliseconds(500);

    /// <param name="wanted">The app's name, or its number in the machine.</param>
    /// <param name="arguments">Not null: a new run of the app is started with them, and is stopped before its first instruction (#204). <paramref name="wanted"/> is then its name.</param>
    /// <param name="programsFor">Where the program file for an architecture and an app's name may be: the one that runs is taken.</param>
    public static async Task<(DebuggedApp? App, string Problem)> AttachAsync(
        DebugLine line, string wanted, string? arguments, Func<string, string, IReadOnlyList<string>> programsFor, Action<string> say, CancellationToken cancellation)
    {
        if (await line.AskAsync("qSupported:swbreak+", cancellation) == null)
            return (null, "the machine does not answer: was it started with --debug-port, is it up, and is no other debugger on the line?");
        var architecture = ArchitectureOf(await line.AskAsync("qXfer:features:read:target.xml:0,400", cancellation));
        if (architecture == null)
            return (null, "the machine does not say what it is");

        // One that a debugger left without letting it go.
        if ((await line.AskAsync("?", cancellation))?.StartsWith('T') == true)
        {
            say("an app is still held for a debugger that has left: it goes on now");
            await line.AskAsync("D", cancellation);
        }

        var problem = await EnableAsync(line, say, cancellation);
        if (problem.Length != 0)
            return (null, problem);
        ulong id = 0;
        var name = wanted;
        if (arguments == null)
        {
            (id, var found, var unknown) = Find(await line.MonitorAsync("apps", cancellation), wanted);
            if (found == null)
                return (null, unknown);
            name = found;
        }

        var programs = new List<(string File, ProgramFile Program)>();
        var files = programsFor(architecture, name);
        problem = $"there is no program file {files[^1]}: build it, or give --program";
        foreach (var file in files.Where(File.Exists))
        {
            var program = ProgramFile.Parse(await File.ReadAllBytesAsync(file, cancellation));
            if (program?.Architecture == architecture)
                programs.Add((file, program));
            else
                problem = program == null ? $"{file} is no program of dotOS" : $"{file} is for {program.Architecture}, and the machine is {architecture}";
        }

        if (programs.Count == 0)
            return (null, problem);
        if (arguments != null)
        {
            (id, problem) = Started(await line.MonitorAsync($"start {name} {arguments}".TrimEnd(), cancellation), name);
            if (problem.Length != 0)
                return (null, problem);
        }

        if ((await line.AskAsync(string.Create(CultureInfo.InvariantCulture, $"vAttach;{id:x}"), cancellation))?.StartsWith('T') != true)
            return (null, $"{name} could not be attached to: it may just have ended");
        string? running = null;
        try
        {
            foreach (var (file, program) in programs)
            {
                if (running == null && await IsRunningAsync(line, program, cancellation))
                    running = file;
            }
        }
        finally
        {
            if (running == null)
                await line.AskAsync(arguments == null ? "D" : "vKill;1", CancellationToken.None);
        }

        return running != null ? (new DebuggedApp(name, architecture, running), "")
            : (null, $"{string.Join(" and ", programs.Select(each => each.File))} is not what runs as {name}: it was built at another time");
    }

    /// <summary>The owner's yes; what is wrong otherwise.</summary>
    internal static async Task<string> EnableAsync(DebugLine line, Action<string> say, CancellationToken cancellation)
    {
        var hasSaid = false;
        while (true)
        {
            var answer = await line.MonitorAsync("enable", cancellation);
            if (answer == null)
                return "the machine stopped answering";
            if (answer.Contains("mode is on", StringComparison.Ordinal))
                return "";
            if (!answer.Contains("is being asked", StringComparison.Ordinal))
                return "the owner of the machine did not allow that, which stands until it restarts";
            if (!hasSaid)
                say("the machine asks its owner whether its logs may be read and its apps debugged: answer there");
            hasSaid = true;
            await Task.Delay(BetweenQuestions, cancellation);
        }
    }

    // Each line: the number, two spaces, the name.
    private static (ulong Id, string? Name, string Problem) Find(string? list, string wanted)
    {
        if (list == null)
            return (0, null, "the machine does not say which apps run");
        var apps = new List<(ulong Id, string Name)>();
        foreach (Match match in AppPattern().Matches(list))
        {
            if (ulong.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                apps.Add((id, match.Groups[2].Value));
        }

        var found = apps.Where(app => app.Name == wanted || app.Id.ToString(CultureInfo.InvariantCulture) == wanted).ToList();
        if (found.Count == 1)
            return (found[0].Id, found[0].Name, "");
        if (found.Count > 1)
            return (0, null, $"{found.Count} apps are called {wanted}: give the number of one: {string.Join(", ", found.Select(app => app.Id))}");
        return (0, null, $"no app {wanted} runs; " + (apps.Count == 0 ? "none does" : "these do: " + string.Join(", ", apps.Select(app => app.Name).Distinct())));
    }

    private static (ulong Id, string Problem) Started(string? answer, string name)
    {
        var match = AppPattern().Match(answer ?? "");
        return match.Success && match.Groups[2].Value == name && ulong.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? (id, "")
            : answer == null ? (0UL, "the machine stopped answering")
            : answer.Contains("no such app", StringComparison.Ordinal) ? (0UL, $"the machine has no app {name}: install it with dk deploy")
            : (0UL, $"{name} did not start; the machine's console says why");
    }

    private static async Task<bool> IsRunningAsync(DebugLine line, ProgramFile program, CancellationToken cancellation)
    {
        var offsets = OffsetPattern().Match(await line.AskAsync("qOffsets", cancellation) ?? "");
        if (!offsets.Success || !ulong.TryParse(offsets.Groups[1].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var load))
            return false;
        foreach (var (address, code) in program.Samples(Samples, SampleBytes))
        {
            var running = await line.ReadAsync(load + address, code.Length, cancellation);
            if (running == null || !running.AsSpan().SequenceEqual(code))
                return false;
        }

        return true;
    }

    private static string? ArchitectureOf(string? description) => description == null ? null
        : description.Contains("<architecture>i386:x86-64<", StringComparison.Ordinal) ? "x64"
        : description.Contains("<architecture>aarch64<", StringComparison.Ordinal) ? "arm64"
        : description.Contains("<architecture>riscv:rv64<", StringComparison.Ordinal) ? "riscv64" : null;

    // Names end up in a path and on the terminal.
    [GeneratedRegex(@"^([0-9]+)  ([A-Za-z0-9][A-Za-z0-9._-]*)\r?$", RegexOptions.Multiline)]
    private static partial Regex AppPattern();

    [GeneratedRegex("^Text=([0-9a-fA-F]+);")]
    private static partial Regex OffsetPattern();
}
