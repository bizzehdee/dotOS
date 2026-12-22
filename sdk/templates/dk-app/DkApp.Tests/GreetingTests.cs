using Xunit;

namespace DkApp.Tests;

public sealed class GreetingTests
{
    [Fact]
    public void GreetsWithoutArguments() => Assert.Equal("hello", Greeting.For([]));

    [Fact]
    public void GreetsEachArgument() => Assert.Equal("hello, a, b", Greeting.For(["a", "b"]));
}
