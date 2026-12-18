using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// The committed unsafe inventory (build/unsafe-inventory.txt, #45) matches the trusted core's code, so every change to
/// unsafe code shows up in review. After reviewing a change, regenerate it with DK_UPDATE_UNSAFE_INVENTORY=1.
/// </summary>
public sealed class UnsafeInventoryTests
{
    [Fact]
    public void TheCommittedInventoryMatchesTheCode()
    {
        var root = RepositoryRoot();
        var path = Path.Combine(root, "build", "unsafe-inventory.txt");
        var generated = UnsafeInventory.Generate(root);
        if (Environment.GetEnvironmentVariable("DK_UPDATE_UNSAFE_INVENTORY") == "1")
            File.WriteAllText(path, generated);

        Assert.True(File.Exists(path), "build/unsafe-inventory.txt is missing: generate it with DK_UPDATE_UNSAFE_INVENTORY=1.");
        var committed = File.ReadAllText(path).Replace("\r\n", "\n");
        if (committed == generated)
            return;

        var before = committed.Split('\n').ToHashSet(StringComparer.Ordinal);
        var after = generated.Split('\n').ToHashSet(StringComparer.Ordinal);
        var added = after.Except(before).Take(20).Select(l => "+ " + l);
        var removed = before.Except(after).Take(20).Select(l => "- " + l);
        Assert.Fail("The unsafe inventory changed. Review these lines, then regenerate build/unsafe-inventory.txt with "
            + "DK_UPDATE_UNSAFE_INVENTORY=1 dotnet test --project tests/Analyzers:\n" + string.Join("\n", removed.Concat(added)));
    }

    [Fact]
    public void TheInventoryListsKnownUnsafeMembersAndNotSafeOnes()
    {
        var inventory = UnsafeInventory.Generate(RepositoryRoot());
        Assert.Contains("src/User/Runtime/PageHeap.cs | DotKernel.User.Runtime.PageHeap | unsafe", inventory, StringComparison.Ordinal);
        Assert.Contains("src/Corlib/System/Runtime/CompilerServices/Unsafe.cs | System.Runtime.CompilerServices.Unsafe | unsafe", inventory, StringComparison.Ordinal);
        Assert.DoesNotContain("src/User/Runtime/AddressRanges.cs | DotKernel.User.Runtime.AddressRanges.Take(", inventory, StringComparison.Ordinal);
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
