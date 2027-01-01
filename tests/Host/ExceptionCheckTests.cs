using Xunit;

namespace DotOS.Tests.Host;

/// <summary>That the text which the kernel tests compare with (#120) is what .NET writes.</summary>
public sealed class ExceptionCheckTests
{
    [Fact]
    public void DotNetWritesWhatIsExpectedOfDotOS() =>
        Assert.Equal(ExceptionCheck.Expected.ReplaceLineEndings("\n"), ExceptionCheck.Run());
}
