using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The disk of <c>dk run --disk</c> (#199): made once, kept after that, and one run's at a time.</summary>
public sealed class KeptDiskTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "kept-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly List<string> _said = [];

    private string Built => Path.Combine(_directory, "disk.img");

    private string Kept => Path.Combine(_directory, "my.img");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ItIsMadeOnceAndThenKept()
    {
        File.WriteAllText(Built, "first");
        Assert.Null(Open());
        Assert.Contains("made ", Assert.Single(_said), StringComparison.Ordinal);
        Assert.Equal("first", File.ReadAllText(Kept));
        Assert.Equal(2, Directory.GetFiles(_directory).Length);

        File.WriteAllText(Kept, "changed by the system");
        _said.Clear();
        Assert.Null(Open());
        Assert.Empty(_said);

        // Writing to it does not make it the later build.
        File.WriteAllText(Built, "second");
        File.SetLastWriteTimeUtc(Built, DateTime.UtcNow.AddMinutes(1));
        Assert.Null(Open());
        Assert.Contains("is newer: delete it", Assert.Single(_said), StringComparison.Ordinal);
        Assert.Equal("changed by the system", File.ReadAllText(Kept));
    }

    [Fact]
    public void ASecondRunIsRefusedUntilTheFirstEnds()
    {
        File.WriteAllText(Built, "system");
        using var second = new KeptDisk();
        using (var first = new KeptDisk())
        {
            Assert.Null(first.Open(Kept, Built, _said.Add));
            Assert.Contains("another run may have open", second.Open(Kept, Built, _said.Add), StringComparison.Ordinal);
        }

        Assert.Null(second.Open(Kept, Built, _said.Add));
    }

    [Fact]
    public void WithoutABuiltImageItSaysSoAndLeavesNothing()
    {
        Assert.Contains("run dk image first", Open(), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory));
        using var kept = new KeptDisk();
        File.WriteAllText(Built, "system");
        Assert.Contains("cannot use ", kept.Open(Path.Combine(_directory, "none", "my.img"), Built, _said.Add), StringComparison.Ordinal);
    }

    private string? Open()
    {
        using var kept = new KeptDisk();
        return kept.Open(Kept, Built, _said.Add);
    }
}
