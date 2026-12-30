using DotOS.ConsoleSubsystem;
using DotOS.Interfaces;
using Xunit;

namespace DotOS.Tests.Analyzers.Permissions;

/// <summary>What counts as an answer at the trusted prompt in text mode.</summary>
public sealed class PromptLineTests
{
    // #224: null is no answer, and the question stays.
    [Theory]
    [InlineData("y", PromptAnswer.Yes)]
    [InlineData("yes", PromptAnswer.Yes)]
    [InlineData("n", PromptAnswer.No)]
    [InlineData("no", PromptAnswer.No)]
    [InlineData("o", PromptAnswer.OnlyThisTime)]
    [InlineData("", null)]
    [InlineData("Y", null)]
    [InlineData("on", null)]
    [InlineData("yy", null)]
    [InlineData("y ", null)]
    [InlineData("yesyes", null)]
    [InlineData("fetch http://10.0.2.2/root.pem /Home", null)]
    [InlineData("run permission-app", null)]
    [InlineData("nx\b", PromptAnswer.No)]
    [InlineData("nonsense\b\b\b\b\b\b", PromptAnswer.No)]
    [InlineData("nonsense\b\b\b\b\b", null)]
    [InlineData("\b\by", PromptAnswer.Yes)]
    public void OnlyAWholeLineIsAnAnswer(string line, PromptAnswer? expected)
    {
        var typed = new PromptLine(canBeOnce: true);
        Assert.Equal(expected, Type(typed, line, false));
        // What came before does not matter to the next line.
        Assert.Equal(PromptAnswer.Yes, Type(typed, "y", false));
        // Too early, or partly.
        Assert.Null(Type(typed, line, true));
        Assert.False(typed.Type('r', isEarly: true, out _));
        Assert.False(typed.Type('\b', isEarly: false, out _));
        Assert.Null(Type(typed, "y", false));
        Assert.Equal(PromptAnswer.Yes, Type(typed, "y", false));
        Assert.Equal(line == "o" ? null : expected, Type(new PromptLine(canBeOnce: false), line, false));

        static PromptAnswer? Type(PromptLine prompt, string text, bool isEarly)
        {
            foreach (var each in text)
                Assert.False(prompt.Type(each, isEarly, out _));
            return prompt.Type('\n', isEarly, out var answer) ? answer : null;
        }
    }
}
