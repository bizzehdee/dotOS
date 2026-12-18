using DotKernel.Abi;
using DotKernel.Core.Elf;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>Where ASLR puts a user image and its stack (#32), over the user halves of Sv39, x64/Sv48 and arm64.</summary>
public sealed class AslrTests
{
    [Theory]
    // Sv39: (2^35 - 1 GiB - 4 MiB) / 4 KiB = 2^22.95 places for the image, (2^37 - 16 MiB) / 4 KiB = 2^24.99 for the stack.
    [InlineData(38, 22, 24)]
    [InlineData(47, 31, 33)]
    [InlineData(48, 32, 34)]
    public void ReportsWholeBitsOfEntropy(int bits, int image, int stack)
    {
        Assert.Equal(image, Aslr.ImageEntropyBits(bits));
        Assert.Equal(stack, Aslr.StackEntropyBits(bits));
    }

    [Theory]
    [InlineData(38)]
    [InlineData(47)]
    [InlineData(48)]
    public void KeepsImageAndStackInDisjointPageAlignedRanges(int bits)
    {
        var random = new Random(bits);
        ulong[] edges = [0, 1, ulong.MaxValue, ulong.MaxValue - 1, 1UL << 63];
        for (var i = 0; i < 100_000; i++)
        {
            var r = i < edges.Length ? edges[i] : (ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63);
            var image = Aslr.ImageBase(r, bits);
            var stack = Aslr.StackTop(r, bits);
            Assert.Equal(0UL, image % Aslr.PageBytes);
            Assert.Equal(0UL, stack % Aslr.PageBytes);
            Assert.InRange(image, Aslr.ImageLowest, (1UL << (bits - 3)) - ElfImage.MaxSpanBytes - Aslr.PageBytes);
            Assert.InRange(stack, 1UL << (bits - 1), (1UL << bits) - Aslr.StackReserve - Aslr.PageBytes);
        }
    }

    [Theory]
    [InlineData(38)]
    [InlineData(47)]
    [InlineData(48)]
    public void LeavesTheRuntimeWindowBetweenTheImageAndTheInitialStack(int bits)
    {
        var low = UserLayout.RuntimeWindowLow(bits);
        var high = UserLayout.RuntimeWindowHigh(bits);
        Assert.True(low < high);
        Assert.Equal(0UL, low % Aslr.PageBytes);
        Assert.Equal(0UL, high % Aslr.PageBytes);

        // The highest image ends at or below the window; the lowest stack's stack, guard page and a TLS block of up
        // to 1 MiB stay above it.
        Assert.True(Aslr.ImageBase(ulong.MaxValue, bits) + ElfImage.MaxSpanBytes <= low);
        var lowestStackTop = Aslr.StackTop(0, bits);
        Assert.True(lowestStackTop - ElfLoaderBytes.Stack - Aslr.PageBytes - (1UL << 20) >= high);
    }

    // The kernel's initial stack size (ElfLoader.StackBytes, which tests/Host does not compile).
    private static class ElfLoaderBytes
    {
        public const ulong Stack = 256 * 1024;
    }

    [Theory]
    [InlineData(1UL << 38, 38)]
    [InlineData(1UL << 47, 47)]
    [InlineData(1UL << 48, 48)]
    public void ReadsTheAddressBitsOfAUserLimit(ulong limit, int bits) => Assert.Equal(bits, Aslr.AddressBits(limit));
}
