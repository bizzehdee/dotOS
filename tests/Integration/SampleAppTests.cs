using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>The example apps (#212) as a person uses them: in the terminal, which is the serial line here, and in windows.</summary>
public sealed class SampleAppTests
{
    private const string Prompt = "(dk> )?";
    private const string Answer = Prompt + "(Higher\\.|Lower\\.|Right.*)";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonUsesTheExamples(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: is there");
        await shell.AskAsync("run count-app one two three", Prompt + "1 line, 3 words, 13 characters");

        // Halving finds any number from 1 to 100 in seven.
        await shell.AskAsync("run guess-app", Prompt + "I'm thinking of a number from 1 to 100.*");
        var (low, high, highers) = (1, 100, 0);
        for (var guesses = 1; ; guesses++)
        {
            Assert.InRange(guesses, 1, 7);
            var guess = (low + high) / 2;
            await person.Qemu.WriteInputAsync($"{guess}\r");
            await shell.SeeAsync(Answer, guesses);
            if (person.Qemu.CountLines(Prompt + "Right.*") != 0)
                break;
            var isHigher = person.Qemu.CountLines(Prompt + "Higher\\.") > highers;
            highers += isHigher ? 1 : 0;
            (low, high) = isHigher ? (guess + 1, high) : (low, guess - 1);
        }

        await shell.SeeAsync(Prompt + "guess-app ended with status 0");

        // Both have the keys once they are open: the text and the start button. What they show then is other than before.
        await shell.AskAsync("run count-app", "user count-app: is open");
        await ChangesAsync(person, () => person.TypeAsync('x'));
        await person.PressAsync("alt", "f4");
        await shell.SeeAsync(Prompt + "count-app ended with status 0", 2);
        await shell.AskAsync("run stopwatch-app", "user stopwatch-app: is open");
        await ChangesAsync(person, () => person.PressAsync("spc"));
        await person.PressAsync("alt", "f4");
        await shell.SeeAsync(Prompt + "stopwatch-app ended with status 0");
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
    }

    private static async Task ChangesAsync(PersonAtScreen person, Func<Task> act)
    {
        var before = Window(await person.LookAsync());
        await act();
        await person.SeeAsync(screen => Window(screen) != before, "a window that answers");
    }

    // The part of the screen where the first windows open, without the bar and its clock.
    private static string Window(Screen screen)
    {
        var hash = new HashCode();
        for (var y = 30; y < 380; y++)
        {
            for (var x = 30; x < 500; x++)
                hash.Add(screen.At(x, y));
        }

        return hash.ToHashCode().ToString("X");
    }
}
