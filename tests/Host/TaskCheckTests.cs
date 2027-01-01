using Xunit;

namespace DotOS.Tests.Host;

/// <summary>That the text which the kernel tests compare with (#231) is what .NET writes.</summary>
public sealed class TaskCheckTests
{
    [Fact]
    public void DotNetWritesWhatIsExpectedOfDotOS() =>
        Assert.Equal(TaskCheck.Expected.ReplaceLineEndings("\n"), TaskCheck.Run());
}
