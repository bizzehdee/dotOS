using Xunit;

namespace DotOS.Tests.Host;

public sealed class GenericStaticsCheckTests
{
    [Fact]
    public void DotNetGivesWhatDotOSIsCheckedAgainst() => Assert.Equal(GenericStaticsCheck.Expected, GenericStaticsCheck.Run());
}
