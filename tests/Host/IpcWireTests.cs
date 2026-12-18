using DotKernel.Ipc;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>The wire format of generated IPC (#46): labels, word counts, and packing strings and bytes into words.</summary>
public sealed class IpcWireTests
{
    [Fact]
    public void LabelsCarryTheProtocolAndTheMethod()
    {
        var label = IpcWire.Label(0x7E57, 0x0102);
        Assert.Equal(0x7E57_0102UL, label);
        Assert.Equal((ushort)0x7E57, IpcWire.Protocol(label));
        Assert.Equal((ushort)0x0102, IpcWire.Method(label));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    [InlineData(524, 132)]
    public void CountsAStringsWordsWithItsLength(int chars, int words) => Assert.Equal(words, IpcWire.StringWords(chars));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(8, 2)]
    [InlineData(9, 3)]
    [InlineData(1_000, 126)]
    public void CountsBytesWordsWithTheirLength(int bytes, int words) => Assert.Equal(words, IpcWire.ByteWords(bytes));

    [Fact]
    public void PacksAndUnpacksRandomStringsAndBytes()
    {
        var random = new Random(46);
        for (var round = 0; round < 2_000; round++)
        {
            var text = new char[random.Next(0, 40)];
            for (var i = 0; i < text.Length; i++)
                text[i] = (char)random.Next(0, 0x10000);
            var words = new ulong[(text.Length + 3) / 4];
            IpcWire.PackChars(text, words);
            var back = new char[text.Length];
            IpcWire.UnpackChars(words, back);
            Assert.Equal(text, back);

            var bytes = new byte[random.Next(0, 70)];
            random.NextBytes(bytes);
            var byteWords = new ulong[(bytes.Length + 7) / 8];
            IpcWire.PackBytes(bytes, byteWords);
            var bytesBack = new byte[bytes.Length];
            IpcWire.UnpackBytes(byteWords, bytesBack);
            Assert.Equal(bytes, bytesBack);
        }
    }

    [Fact]
    public void PacksLittleEndianSoTheLayoutIsFixed()
    {
        var words = new ulong[1];
        IpcWire.PackChars("ABCD", words);
        Assert.Equal(0x0044_0043_0042_0041UL, words[0]);
        IpcWire.PackBytes(new byte[] { 1, 2, 3 }, words);
        Assert.Equal(0x03_02_01UL, words[0]);
    }
}
