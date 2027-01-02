namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>Locates the repository and the build output the tests inspect.</summary>
public static class RepositoryLayout
{
    private static readonly Lazy<string> Root = new(FindRoot);

    public static string RepositoryRoot => Root.Value;

    public static string OutDirectory => Path.Combine(RepositoryRoot, "out");

    public static string KernelObject(string arch) => RequireBuilt(Path.Combine(OutDirectory, arch, "obj", "kernel.o"));

    public static string KernelImage(string arch) => RequireBuilt(Path.Combine(OutDirectory, arch, "kernel.elf"));

    /// <summary>Init as build.sh linked it for <paramref name="arch"/> (#30), before it went into the initrd.</summary>
    public static string InitImage(string arch) => RequireBuilt(Path.Combine(OutDirectory, arch, "user", "init"));

    /// <summary>The image for people with the programs of the tests as well (#265).</summary>
    public static string DiskImageWithTests => RequireBuilt(Path.Combine(OutDirectory, "disk-with-tests.img"));

    /// <summary>The disk image whose kernel command line makes the kernel end QEMU after booting.</summary>
    public static string TestDiskImage => RequireBuilt(Path.Combine(OutDirectory, "disk-test.img"));

    /// <summary>The disk image build.sh makes for a test scenario (build/lib/image.sh lists them).</summary>
    public static string ScenarioDiskImage(string scenario) =>
        RequireBuilt(Path.Combine(OutDirectory, $"disk-test-{scenario}.img"));

    public static string RunScript => Path.Combine(RepositoryRoot, "build", "run.sh");

    public static string KernelSource(string relativePath) => Path.Combine(RepositoryRoot, "src", "Kernel", relativePath);

    public static string ProbeObject(string arch) => RequireBuilt(Path.Combine(OutDirectory, arch, "probe", "probe.o"));

    /// <summary>The checked-in list of native symbols ILC demands for <paramref name="arch"/>.</summary>
    public static string NativeSymbolList(string arch) => Path.Combine(RepositoryRoot, "build", "ilc-native-symbols", arch + ".txt");

    public static string RequireBuilt(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Build output '{path}' is missing. Run build/build.sh --arch all (or build/test.sh) before the tests.", path);
        }

        return path;
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json")) && Directory.Exists(Path.Combine(directory.FullName, "src", "Kernel")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException($"No repository root (global.json beside src/Kernel) above '{AppContext.BaseDirectory}'.");
    }
}
