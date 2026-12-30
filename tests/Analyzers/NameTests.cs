using System.Text.RegularExpressions;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The system is dotOS (#188). DotKernel is the kernel's own name: its namespaces and its assembly, wherever they are used.</summary>
public sealed partial class NameTests
{
    private static readonly string[] Extensions = [".cs", ".csproj", ".props", ".targets", ".sh", ".S", ".json", ".config", ".in", ".globalconfig"];

    // The first two say where an earlier build put its key; the third has a signature of the old name, made with a key that is gone.
    private static readonly string[] Exceptions =
        ["tools/Sign/Signer.cs", "tests/Analyzers/SignerTests.cs", "tests/UserPrograms/Shared/CryptoVectors.cs", "tests/Analyzers/NameTests.cs"];

    [GeneratedRegex(@"dotkernel(?!([._])(Core|Hal|Kernel)\b|_(Core|Hal|Kernel)_)", RegexOptions.IgnoreCase)]
    private static partial Regex OldName();

    [Fact]
    public void TheOldNameIsOnlyTheKernels()
    {
        var root = RepositoryRoot();
        var found = new List<string>();
        foreach (var top in (string[])["build", "samples", "sdk", "src/Abi", "src/Analyzers", "src/Corlib", "src/Corlib.Safe", "src/User", "tests", "tools"])
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, top), "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (name.Contains("/bin/", StringComparison.Ordinal) || name.Contains("/obj/", StringComparison.Ordinal)
                    || !Extensions.Contains(Path.GetExtension(path)) || Exceptions.Contains(name))
                    continue;
                if (OldName().IsMatch(name) || OldName().IsMatch(File.ReadAllText(path)))
                    found.Add(name);
            }
        }

        Assert.Empty(found);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Kernel")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("the repository root was not found above the test's directory");
    }
}
