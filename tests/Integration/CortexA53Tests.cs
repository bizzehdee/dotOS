using System.Buffers.Binary;
using DotOS.CortexA53;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>No arm64 image has a sequence that a Cortex-A53 gets wrong (#244). QEMU does not have the faults, so this looks at the code.</summary>
public sealed class CortexA53Tests
{
    [Fact]
    public void NoArm64ImageHasASequenceOfTheErrata()
    {
        var arm64 = Path.Combine(RepositoryLayout.OutDirectory, "arm64");
        string[] images =
        [
            RepositoryLayout.KernelImage("arm64"),
            RepositoryLayout.RequireBuilt(Path.Combine(arm64, "kernel8.elf")),
            .. Directory.GetFiles(Path.Combine(arm64, "user")).Where(IsElf),
        ];
        // The kernel, the shim and every program: more than there is any danger of missing by a wrong path.
        Assert.True(images.Length > 50, $"Only {images.Length} images were found.");

        var found = images.SelectMany(image => CortexA53Errata.Find(File.ReadAllBytes(image))
            .Select(place => $"{Path.GetFileName(image)}: erratum {place.Erratum} at 0x{place.Address:x}"));
        Assert.Empty(found);
    }

    private static bool IsElf(string path)
    {
        using var file = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        return file.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false) == magic.Length && BinaryPrimitives.ReadUInt32BigEndian(magic) == 0x7F45_4C46;
    }
}
