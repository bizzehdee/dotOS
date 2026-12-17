using DotKernel.Core.Boot;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed class SipHash24Tests
{
    // The reference implementation's SipHash-2-4 vectors (vectors.h, vectors_sip64, at
    // https://github.com/veorq/SipHash/blob/32d067603b93b47828700880649198e0bfbbcffa/vectors.h): key 00 01 .. 0f, message 00 01 .. (n - 1) for n = 0 to 63, each
    // output read as a little-endian 64-bit value.
    private static readonly ulong[] Expected =
    [
        0x726FDB47DD0E0E31UL,
        0x74F839C593DC67FDUL,
        0x0D6C8009D9A94F5AUL,
        0x85676696D7FB7E2DUL,
        0xCF2794E0277187B7UL,
        0x18765564CD99A68DUL,
        0xCBC9466E58FEE3CEUL,
        0xAB0200F58B01D137UL,
        0x93F5F5799A932462UL,
        0x9E0082DF0BA9E4B0UL,
        0x7A5DBBC594DDB9F3UL,
        0xF4B32F46226BADA7UL,
        0x751E8FBC860EE5FBUL,
        0x14EA5627C0843D90UL,
        0xF723CA908E7AF2EEUL,
        0xA129CA6149BE45E5UL,
        0x3F2ACC7F57C29BDBUL,
        0x699AE9F52CBE4794UL,
        0x4BC1B3F0968DD39CUL,
        0xBB6DC91DA77961BDUL,
        0xBED65CF21AA2EE98UL,
        0xD0F2CBB02E3B67C7UL,
        0x93536795E3A33E88UL,
        0xA80C038CCD5CCEC8UL,
        0xB8AD50C6F649AF94UL,
        0xBCE192DE8A85B8EAUL,
        0x17D835B85BBB15F3UL,
        0x2F2E6163076BCFADUL,
        0xDE4DAAACA71DC9A5UL,
        0xA6A2506687956571UL,
        0xAD87A3535C49EF28UL,
        0x32D892FAD841C342UL,
        0x7127512F72F27CCEUL,
        0xA7F32346F95978E3UL,
        0x12E0B01ABB051238UL,
        0x15E034D40FA197AEUL,
        0x314DFFBE0815A3B4UL,
        0x027990F029623981UL,
        0xCADCD4E59EF40C4DUL,
        0x9ABFD8766A33735CUL,
        0x0E3EA96B5304A7D0UL,
        0xAD0C42D6FC585992UL,
        0x187306C89BC215A9UL,
        0xD4A60ABCF3792B95UL,
        0xF935451DE4F21DF2UL,
        0xA9538F0419755787UL,
        0xDB9ACDDFF56CA510UL,
        0xD06C98CD5C0975EBUL,
        0xE612A3CB9ECBA951UL,
        0xC766E62CFCADAF96UL,
        0xEE64435A9752FE72UL,
        0xA192D576B245165AUL,
        0x0A8787BF8ECB74B2UL,
        0x81B3E73D20B49B6FUL,
        0x7FA8220BA3B2ECEAUL,
        0x245731C13CA42499UL,
        0xB78DBFAF3A8D83BDUL,
        0xEA1AD565322A1A0BUL,
        0x60E61C23A3795013UL,
        0x6606D7E446282B93UL,
        0x6CA4ECB15C5F91E1UL,
        0x9F626DA15C9625F3UL,
        0xE51B38608EF25F57UL,
        0x958A324CEB064572UL
    ];

    private const ulong Key0 = 0x0706_0504_0302_0100;
    private const ulong Key1 = 0x0F0E_0D0C_0B0A_0908;

    [Fact]
    public void MatchesEveryReferenceVector()
    {
        for (var length = 0; length < Expected.Length; length++)
        {
            var hash = new SipHash24(Key0, Key1);
            for (var i = 0; i < length; i++)
                hash.AppendByte((byte)i);
            Assert.True(Expected[length] == hash.Finish(), $"message of {length} bytes");
        }
    }

    [Fact]
    public void AppendingAWordEqualsAppendingItsBytesLeastSignificantFirst()
    {
        var bytes = new SipHash24(Key0, Key1);
        for (var i = 0; i < 8; i++)
            bytes.AppendByte((byte)i);

        var word = new SipHash24(Key0, Key1);
        word.AppendUInt64(0x0706_0504_0302_0100);

        Assert.Equal(Expected[8], bytes.Finish());
        Assert.Equal(Expected[8], word.Finish());
    }
}
