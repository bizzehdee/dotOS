using System.Runtime.InteropServices;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>The corlib's block copies and fills (#88), against a copy through a temporary and a loop over bytes, at every place within a word.</summary>
public sealed class SpanHelpersTests
{
    private const int Margin = 16;
    private const int MostBytes = 100;
    private const int NoAccess = 0;
    private const int ReadAndWrite = 3;

    [Fact]
    public void ACopyIsRightAtEveryPlaceInAWordAndTouchesNothingElse()
    {
        for (var from = 0; from < 8; from++)
        {
            for (var to = 0; to < 8; to++)
            {
                for (var length = 0; length <= MostBytes; length++)
                {
                    var source = Random(Margin + 8 + MostBytes + Margin);
                    var target = Random(source.Length);
                    var expected = target.ToArray();
                    source.AsSpan(Margin + from, length).CopyTo(expected.AsSpan(Margin + to));
                    SpanHelpers.Memmove(ref target[Margin + to], ref source[Margin + from], (nuint)length);
                    Assert.Equal(expected, target);
                }
            }
        }
    }

    [Fact]
    public void OverlappingPlacesAreCopiedAsThroughATemporary()
    {
        for (var from = 0; from < 48; from++)
        {
            for (var to = 0; to < 48; to++)
            {
                for (var length = 0; length <= MostBytes; length++)
                {
                    var bytes = Random(Margin + 48 + MostBytes + Margin);
                    var expected = bytes.ToArray();
                    bytes.AsSpan(Margin + from, length).ToArray().CopyTo(expected.AsSpan(Margin + to));
                    SpanHelpers.Memmove(ref bytes[Margin + to], ref bytes[Margin + from], (nuint)length);
                    Assert.True(expected.AsSpan().SequenceEqual(bytes), $"{length} bytes from {from} to {to}");
                }
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0xA5)]
    public void AFillIsRightAtEveryPlaceInAWordAndTouchesNothingElse(byte value)
    {
        for (var to = 0; to < 8; to++)
        {
            for (var length = 0; length <= MostBytes; length++)
            {
                var bytes = Random(Margin + 8 + MostBytes + Margin);
                var expected = bytes.ToArray();
                Array.Fill(expected, value, Margin + to, length);
                SpanHelpers.Fill(ref bytes[Margin + to], value, (nuint)length);
                Assert.Equal(expected, bytes);
            }
        }
    }

    // A word that is read can have bytes beyond the source, but the page before or after it may not be there.
    [Fact]
    public unsafe void NothingOutsideTheSourcesPageIsRead()
    {
        var page = Environment.SystemPageSize;
        using var pages = new NativeBuffer(3 * page, page);
        var start = pages.Pointer;
        try
        {
            Assert.Equal(0, Protect(start, (nuint)page, NoAccess));
            Assert.Equal(0, Protect(start + (2 * page), (nuint)page, NoAccess));
            var target = new byte[MostBytes + 8];
            for (var length = 1; length <= MostBytes; length++)
            {
                for (var to = 0; to < 8; to++)
                {
                    SpanHelpers.Memmove(ref target[to], ref start[page], (nuint)length);
                    SpanHelpers.Memmove(ref target[to], ref start[(2 * page) - length], (nuint)length);
                }
            }
        }
        finally
        {
            Protect(start, (nuint)(3 * page), ReadAndWrite);
        }
    }

    [DllImport("libc", EntryPoint = "mprotect")]
    private static extern unsafe int Protect(byte* start, nuint length, int access);

    private static byte[] Random(int length)
    {
        var bytes = new byte[length];
        System.Random.Shared.NextBytes(bytes);
        return bytes;
    }
}
