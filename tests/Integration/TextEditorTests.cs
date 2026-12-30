using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The Text Editor (#99) as a person uses it by keyboard: a text is written and saved to /Home, then the largest one that it takes is opened, changed and saved. What is on
/// the disk afterwards is read here.
/// </summary>
public sealed class TextEditorTests
{
    private const string App = "user text-editor: ";
    private const string Asks = "user picker: asks for text-editor";
    private const int Largest = 1 << 20;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonWritesATextAndChangesALargeOne(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-editor-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.ScenarioDiskImage("desktop"), disk);
            var volume = $"{disk}@@{(long)SystemDisk.FirstSector * 512}";
            var large = string.Concat(Enumerable.Range(0, Largest / 32).Select(i => $"line {i:00000} is thirty-two long.\n"))[1..];
            var file = Path.Combine(directory, "large.txt");
            await File.WriteAllTextAsync(file, large, cancellation);
            await SystemDisk.RunToolAsync(directory, "mmd", "-i", volume, "::/Home");
            await SystemDisk.RunToolAsync(directory, "mcopy", "-i", volume, file, "::/Home/large.txt");

            await using (var person = await PersonAtScreen.StartAsync(arch, "", disk))
            {
                var shell = person.Shell;
                await shell.SeeAsync("user desktop: is there");
                await shell.AskAsync("run text-editor", App + "is open");
                await person.TypeLineAsync("one");
                await person.TypeLineAsync("two");
                await AskAsync("s", 1);
                await person.PressAsync("ret");
                await shell.SeeAsync(App + "saved a text");

                // The list has "..", then the files by name.
                await AskAsync("o", 2);
                await person.PressAsync("down");
                await person.PressAsync("down");
                await person.PressAsync("ret");
                await shell.SeeAsync(App + "opened a text");
                await person.TypeAsync('x');
                await person.PressAsync("ctrl", "s");
                await shell.SeeAsync(App + "saved a text", 2);
                await person.PressAsync("ctrl", "q");
                await shell.SeeAsync("(dk> )?text-editor ended with status 0");
                await shell.AskAsync("cat /Home/text.txt", "two");
                Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);

                async Task AskAsync(string key, int times)
                {
                    await person.PressAsync("ctrl", key);
                    await shell.SeeAsync(Asks, times);
                    await person.SeeAsync(PickerTests.IsAsking, "the dialog");
                }
            }

            File.Delete(file);
            await SystemDisk.RunToolAsync(directory, "mcopy", "-i", volume, "::/Home/large.txt", file);
            Assert.True("x" + large == await File.ReadAllTextAsync(file, cancellation), "the large text is not what was saved");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
