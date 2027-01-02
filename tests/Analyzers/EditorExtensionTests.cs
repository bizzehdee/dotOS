using System.IO.Compression;
using System.Xml.Linq;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The VS Code extension as a file (#210), and how it finds what it starts on each system.</summary>
public sealed class EditorExtensionTests
{
    private static readonly string Extension = Path.Combine(RepositoryLayout.RepositoryRoot, ".vscode", "extensions", "dotos-debug");
    private static readonly string Licence = Path.Combine(RepositoryLayout.RepositoryRoot, "LICENSE");

    [Fact]
    public async Task TheFileHasTheExtensionAndNothingElse()
    {
        var work = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "vsix-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var (first, second) = (Path.Combine(work, "1.vsix"), Path.Combine(work, "2.vsix"));
            foreach (var file in new[] { first, second })
                Assert.Equal(0, (await PackAsync(Extension, file)).ExitCode);
            var token = TestContext.Current.CancellationToken;
            Assert.Equal(await File.ReadAllBytesAsync(first, token), await File.ReadAllBytesAsync(second, token));

            await using var archive = await ZipFile.OpenReadAsync(first, token);
            Assert.Equal(["[Content_Types].xml", "extension.vsixmanifest", "extension/LICENSE.txt", "extension/README.md", "extension/extension.js", "extension/package.json"],
                archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
            await using var manifest = await archive.GetEntry("extension.vsixmanifest")!.OpenAsync(token);
            var root = (await XDocument.LoadAsync(manifest, LoadOptions.None, token)).Root!;
            var identity = root.Descendants().Single(element => element.Name.LocalName == "Identity");
            Assert.Equal(("dotos-debug", "dotos"), ((string?)identity.Attribute("Id"), (string?)identity.Attribute("Publisher")));
            foreach (var asset in root.Descendants().Where(element => element.Name.LocalName == "Asset"))
                Assert.NotNull(archive.GetEntry((string)asset.Attribute("Path")!));

            // Something that was left there by accident goes into no file that others install.
            var copy = Directory.CreateDirectory(Path.Combine(work, "copy")).FullName;
            foreach (var file in Directory.EnumerateFiles(Extension))
                File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
            await File.WriteAllTextAsync(Path.Combine(copy, "notes.txt"), "", token);
            var refused = await PackAsync(copy, Path.Combine(work, "3.vsix"));
            Assert.True(refused.ExitCode == 1 && refused.StandardError.Contains("'notes.txt' is no part of the extension", StringComparison.Ordinal), refused.Transcript);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    [Theory]
    [InlineData("findGdb('linux', 'x64', { PATH: 'relative:/a:/b' }, f => f === '/b/gdb' || f === '/a/gdb')", "/a/gdb")]
    [InlineData("findGdb('linux', 'x64', { PATH: '/a:/b' }, f => f === '/b/gdb-multiarch' || f === '/a/gdb')", "/b/gdb-multiarch")]
    [InlineData("findGdb('linux', 'x64', {}, () => true)", "")]
    [InlineData("findGdb('darwin', 'arm64', { PATH: '/usr/bin' }, f => f === '/opt/homebrew/bin/gdb')", "/opt/homebrew/bin/gdb")]
    [InlineData("findGdb('win32', 'arm64', { PATH: 'C:\\\\W' }, f => f.includes('msys'))", @"C:\msys64\clangarm64\bin\gdb-multiarch.exe")]
    [InlineData("findGdb('win32', 'x64', { DOTOS_BASH: 'E:\\\\m\\\\usr\\\\bin\\\\bash.exe' }, () => true)", @"E:\m\ucrt64\bin\gdb-multiarch.exe")]
    [InlineData("show(forScript(['/r/d.sh', 'a'], 'linux', 'x64', undefined, () => true))", "/r/d.sh a")]
    [InlineData("show(forScript(['/r/d.sh', 'a'], 'darwin', 'x64', undefined, f => f === '/usr/local/bin/bash'))", "/usr/local/bin/bash /r/d.sh a")]
    [InlineData("show(forScript(['D:\\\\r\\\\d.sh', 'a'], 'win32', 'x64', undefined, () => true))", @"C:\msys64\usr\bin\bash.exe -l D:/r/d.sh a UCRT64")]
    public async Task WhatItStartsIsFoundOnEachSystem(string call, string expected)
    {
        if (!(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(directory => File.Exists(Path.Combine(directory, "node"))))
            Assert.Skip("the extension's own functions need Node.js, which the build does not");
        var script = $$"""
            const Module = require('module'); const load = Module._load;
            Module._load = (name, ...rest) => name === 'vscode' ? {} : load(name, ...rest);
            const { findGdb, forScript } = require({{System.Text.Json.JsonSerializer.Serialize(Path.Combine(Extension, "extension.js"))}});
            const show = ({ command, args, env }) => [command, ...args, ...(env.MSYSTEM ? [env.MSYSTEM] : [])].join(' ');
            console.log({{call}} ?? '');
            """;
        var result = await ExternalProcess.RunAsync("node", ["-e", script], AppContext.BaseDirectory, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal((0, expected), (result.ExitCode, result.StandardOutput.TrimEnd()));
    }

    private static Task<ProcessResult> PackAsync(string directory, string output) => ExternalProcess.RunAsync("dotnet",
        ["run", "--file", Path.Combine(RepositoryLayout.RepositoryRoot, "build", "tools", "Vsix.cs"), "--", directory, Licence, output], RepositoryLayout.RepositoryRoot, TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken);
}
