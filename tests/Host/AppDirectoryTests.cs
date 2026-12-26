using DotKernel.ApiNative;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>Which apps can have a directory of their own (#74): only those whose name can mean no other's, on a volume that ignores case and has short names.</summary>
public sealed class AppDirectoryTests
{
    [Theory]
    [InlineData("greeter-app")]
    [InlineData("a")]
    [InlineData("org.example.editor_2")]
    public void PlainNamesAreTaken(string name) => Assert.True(AppDirectory.IsName(name));

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("Greeter-App")]
    [InlineData("greete~1")]
    [InlineData("editor.")]
    [InlineData("editor ")]
    [InlineData(".hidden")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("../other")]
    [InlineData("caf\u00e9")]
    [InlineData("a\0b")]
    public void NamesThatCouldMeanAnothersAreRefused(string name) => Assert.False(AppDirectory.IsName(name));

    [Fact]
    public void LongNamesAreRefused()
    {
        Assert.True(AppDirectory.IsName(new string('a', 64)));
        Assert.False(AppDirectory.IsName(new string('a', 65)));
    }
}
