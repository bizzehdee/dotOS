// Finds QEMU's UEFI firmware for an architecture from QEMU's firmware descriptors
// (docs/interop/firmware.json in QEMU), so no build step assumes where a host installs it.
// Usage: dotnet run --file build/tools/FindFirmware.cs -- <qemu-system binary> <x64|arm64|riscv64> [secure-boot]
// With secure-boot: one that has it, and whose template has no keys yet (#106).
// Prints three lines: the code image, the variable-store template, and their format.
using System.Diagnostics;
using System.Text.Json;

var secureBoot = args is [_, _, "secure-boot"];
if (args.Length != 2 && !secureBoot)
    return Fail("usage: FindFirmware.cs <qemu-system binary> <x64|arm64|riscv64> [secure-boot]");

// The QEMU architecture name, and the start of the versioned machine names run.sh uses (q35, virt).
(string Architecture, string MachinePrefix)? target = args[1] switch
{
    "x64" => ("x86_64", "pc-q35-"),
    "arm64" => ("aarch64", "virt-"),
    "riscv64" => ("riscv64", "virt-"),
    _ => null,
};
if (target is not var (architecture, machinePrefix))
    return Fail($"unsupported architecture '{args[1]}'");

// Later directories override earlier ones file by file; the merged set is tried in file-name order.
var descriptors = new SortedDictionary<string, string>(StringComparer.Ordinal);
foreach (var directory in SearchDirectories(args[0]))
{
    if (!Directory.Exists(directory))
        continue;
    foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        descriptors[Path.GetFileName(file)] = file;
}

string[] unwanted = secureBoot ? ["enrolled-keys"] : ["secure-boot", "enrolled-keys", "requires-smm"];
foreach (var file in descriptors.Values)
{
    using var document = JsonDocument.Parse(File.ReadAllText(file));
    var root = document.RootElement;
    if (!Strings(root, "interface-types").Contains("uefi") || Strings(root, "features").Any(unwanted.Contains)
        || (secureBoot && !Strings(root, "features").Contains("secure-boot")))
        continue;
    if (!root.TryGetProperty("targets", out var targets) || !targets.EnumerateArray().Any(entry =>
            entry.GetProperty("architecture").GetString() == architecture &&
            Strings(entry, "machines").Any(pattern => machinePrefix.StartsWith(pattern.TrimEnd('*'), StringComparison.Ordinal))))
        continue;
    if (!root.TryGetProperty("mapping", out var mapping) || mapping.GetProperty("device").GetString() != "flash" ||
        !mapping.TryGetProperty("executable", out var code) || !mapping.TryGetProperty("nvram-template", out var vars))
        continue;

    var format = code.GetProperty("format").GetString();
    if (vars.GetProperty("format").GetString() != format)
        continue;
    var (codeFile, varsFile) = (Installed(code, file), Installed(vars, file));
    if (codeFile == null || varsFile == null)
        continue;
    Console.WriteLine(codeFile);
    Console.WriteLine(varsFile);
    Console.WriteLine(format);
    return 0;
}

return Fail($"no QEMU firmware descriptor offers UEFI {(secureBoot ? "with" : "without")} Secure Boot for {architecture} ({machinePrefix}*). " +
            "Install the UEFI firmware package for it, or set DK_FIRMWARE_CODE and DK_FIRMWARE_VARS.");

// The descriptor has the path from where QEMU was built, which on Windows is none: there the image is in the directory above it.
static string? Installed(JsonElement image, string descriptor)
{
    var path = image.GetProperty("filename").GetString() ?? "";
    if (File.Exists(path))
        return path;
    var beside = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(descriptor)) ?? "", path[(path.LastIndexOf('/') + 1)..]);
    return File.Exists(beside) ? beside : null;
}

static int Fail(string message)
{
    Console.Error.WriteLine($"error: {message}");
    return 1;
}

static IEnumerable<string> Strings(JsonElement element, string property) =>
    element.TryGetProperty(property, out var array) ? array.EnumerateArray().Select(item => item.GetString() ?? "") : [];

// QEMU's data directories (from `-L help`), then the system and user configuration directories.
static IEnumerable<string> SearchDirectories(string qemu)
{
    var start = new ProcessStartInfo(qemu, ["-L", "help"]) { RedirectStandardOutput = true, UseShellExecute = false };
    using (var process = Process.Start(start) ?? throw new InvalidOperationException($"could not start {qemu}"))
    {
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            yield return Path.Combine(line, "firmware");
    }

    if (!OperatingSystem.IsWindows())
        yield return "/etc/qemu/firmware";
    var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
    if (string.IsNullOrEmpty(config))
        config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
    yield return Path.Combine(config, "qemu", "firmware");
}
