using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>Files (#99) as a person uses it by keyboard: a file is copied into a folder and removed there, and the program holds what it needs and nothing else.</summary>
public sealed class FilesTests
{
    private const string Prompt = "(dk> )?";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonCopiesAndRemovesAFile(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: is there");
        await shell.AskAsync("mkdir /Home/letters", Prompt + "(made /Home/letters|/Home/letters is there already)");
        await shell.AskAsync("append /Home/a.txt hello", Prompt + "appended to /Home/a.txt");
        await person.PressAsync("meta_l");
        await person.PressAsync("tab");
        await person.PressAsync("ret");
        await shell.SeeAsync("user files: holds endpoint\\(send\\) - - - endpoint\\(send\\)");
        await shell.SeeAsync("user files: is open");

        // letters/ comes first.
        await person.PressAsync("down");
        await person.PressAsync("ctrl", "c");
        await person.PressAsync("up");
        await person.PressAsync("ret");
        await person.PressAsync("ctrl", "v");
        await shell.AskAsync("cat /Home/letters/a.txt", Prompt + "hello");
        await person.PressAsync("delete");
        await person.PressAsync("tab");
        await person.PressAsync("ret");
        await shell.AskAsync("cat /Home/letters/a.txt", Prompt + "there is no /Home/letters/a.txt");
        await shell.AskAsync("cat /Home/a.txt", Prompt + "hello");
        await person.PressAsync("ctrl", "q");
        await shell.AskAsync("memory", ".*left for more programs: .*");
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
        Assert.DoesNotContain("files ended", person.Qemu.OutputSoFar);
    }
}
