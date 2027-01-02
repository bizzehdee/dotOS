using System.Buffers.Binary;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using DotOS.Crypto;
using DotOS.PackageSubsystem;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>The package format (#78): what <see cref="Packager"/> writes with .NET's cryptography, read with the system's.</summary>
public sealed class PackageHeaderTests : IDisposable
{
    private static readonly PackagedFile[] Files =
    [
        new("x64", "greeter", [1, 2, 3]), new("arm64", "greeter", [4, 5]), new("any", "resources/words.txt", "hello"u8.ToArray()), new("any", "resources/empty", []),
    ];

    private readonly string _keys = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"package-keys-{Guid.NewGuid():N}")).FullName;
    private readonly P384PublicKey _key;

    public PackageHeaderTests()
    {
        Signer.EnsureKey(_keys);
        _key = P384PublicKey.FromPem(File.ReadAllText(Path.Combine(_keys, Signer.PublicKeyFile)))!;
    }

    public void Dispose() => Directory.Delete(_keys, recursive: true);

    [Fact]
    public void WhatIsPackedIsRead()
    {
        var package = Packager.Pack("App", "greeter", "1.20.3", Files, _keys);
        var header = Read(package, out var contents, out var problem);
        Assert.True(header != null, problem);
        Assert.Equal(("App", "greeter", "1.20.3"), (header.Kind, header.Name, header.Version.ToString()));
        Assert.Equal((ulong)contents.Length, header.ContentBytes);
        Assert.Equal(Files.Select(file => (file.Architecture, file.Path)), header.Files.Select(file => (file.Architecture, file.Path)));
        foreach (var (file, expected) in header.Files.Zip(Files))
        {
            var content = contents.AsSpan((int)file.Offset, (int)file.Length).ToArray();
            Assert.Equal(expected.Content, content);
            Assert.Equal(Convert.ToHexStringLower(SHA384.HashData(content)), file.Hash);
        }

        Assert.Equal(3UL, header.Find("x64", "greeter")!.Length);
        Assert.Null(header.Find("riscv64", "greeter"));
        Assert.NotNull(header.Find("riscv64", "resources/words.txt"));
    }

    [Fact]
    public void ADebugBuildSaysSo()
    {
        var header = Read(Packager.Pack("App", "greeter", "1.20.3", Files, _keys, isDebugBuild: true), out _, out var problem);
        Assert.True(header != null, problem);
        Assert.Equal((true, "1.20.3 (debug build)", "1.20.3"), (header.IsDebugBuild, header.VersionText, header.Version.ToString()));
        Assert.Equal(Files.Length, header.Files.Count);
        header = Read(Packager.Pack("App", "greeter", "1.20.3", Files, _keys), out _, out _);
        Assert.Equal((false, "1.20.3"), (header!.IsDebugBuild, header.VersionText));
    }

    [Fact]
    public void AChangeOfAnyByteIsRefused()
    {
        // The contents are held by their hashes, which are in the text.
        var package = Packager.Pack("App", "greeter", "1.0.0", Files, _keys);
        Assert.NotNull(Read(package, out var contents, out _));
        for (var i = 0; i < package.Length - contents.Length; i++)
        {
            foreach (var flip in (byte[])[0x01, 0x20, 0x80])
            {
                var changed = (byte[])package.Clone();
                changed[i] ^= flip;
                Assert.True(Read(changed, out _, out _) == null, $"byte {i} with {flip:x2}");
            }
        }

        for (var length = 0; length < package.Length - contents.Length; length++)
            Assert.Null(Read(package[..length], out _, out _));
    }

    [Fact]
    public void AnotherKeyIsRefused()
    {
        var others = Directory.CreateDirectory(Path.Combine(_keys, "others")).FullName;
        Signer.EnsureKey(others);
        Assert.Null(Read(Packager.Pack("App", "greeter", "1.0.0", Files, others), out _, out var problem));
        Assert.Equal("it is signed with another key", problem);

        // Also when it says that it is with this one.
        using var other = Signer.LoadPrivateKey(others);
        Assert.Null(Read(Packager.Assemble(Header("App", "greeter", "1.0.0", Line()), [], other), out _, out problem));
        Assert.Equal("its signature does not verify", problem);
    }

    [Theory]
    [InlineData("App", "Greeter", "1.0.0", null)]
    [InlineData("App", "..", "1.0.0", null)]
    [InlineData("App", "a/b", "1.0.0", null)]
    [InlineData("App", "greeter", "1.0", null)]
    [InlineData("App", "greeter", "1.0.00", null)]
    [InlineData("App", "greeter", "1.0.-1", null)]
    [InlineData("App", "greeter", "1.0.1234567890", null)]
    [InlineData("App", "greeter", "1.0.0", "")]
    [InlineData("App", "greeter", "1.0.0", "build debug")]
    [InlineData("App", "greeter", "1.0.0", "build release\nfile x64 1 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "build debug\nbuild debug\nfile x64 1 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH a\nbuild debug")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH ../up")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH /top")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH a//b")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH a/")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH Big")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH short~1")]
    [InlineData("App", "greeter", "1.0.0", "file mips 1 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "file x64 01 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "file x64 67108865 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "file x64 99999999999999999999 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 abcdef a")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH a more")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH a\nfile x64 1 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "file x64 1 HASH a\nfile any 1 HASH a")]
    [InlineData("App", "greeter", "1.0.0", "file any 1 HASH a\nfile x64 1 HASH a/b")]
    [InlineData("App", "greeter", "1.0.0", "file any 1 HASH a/b\nfile x64 1 HASH a")]
    public void WhatIsWrongIsRefusedAlsoWhenItIsSigned(string kind, string name, string version, string? files)
    {
        using var key = Signer.LoadPrivateKey(_keys);
        var lines = files == null ? Line() : files.Length == 0 ? "" : files.Replace("HASH", new string('a', 96), StringComparison.Ordinal) + "\n";
        Assert.Null(Read(Packager.Assemble(Header(kind, name, version, lines), [], key), out _, out _));
    }

    [Fact]
    public void AProgramsRecordIsNoPackage()
    {
        // Signed with the same key, but its first line is another.
        using var key = Signer.LoadPrivateKey(_keys);
        var text = Header("App", "greeter", "1.0.0", Line()).Replace(Packager.FormatLine, Signer.FormatLine, StringComparison.Ordinal);
        Assert.Null(Read(Packager.Assemble(text, [], key), out _, out var problem));
        Assert.Equal("its format or algorithm is not one that this system knows", problem);
    }

    [Fact]
    public void AnyBytesAreSurvived()
    {
        var random = new Random(78);
        for (var round = 0; round < 20_000; round++)
        {
            var bytes = new byte[random.Next(0, 400)];
            random.NextBytes(bytes);
            if (round % 2 == 0)
                bytes = [.. bytes, .. "\nsignature "u8, .. Encoding.ASCII.GetBytes(Convert.ToBase64String(bytes)), (byte)'\n'];
            Assert.Null(PackageHeader.Read(bytes, _key, out _));
            PackageHeader.TryReadPrefix(bytes, out _);
        }
    }

    [Theory]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("1.0.10", "1.0.9", 1)]
    [InlineData("1.9.9", "2.0.0", -1)]
    [InlineData("0.10.0", "0.9.999999999", 1)]
    public void VersionsAreComparedByNumber(string left, string right, int expected)
    {
        Assert.True(PackageVersion.TryParse(left, out var a) && PackageVersion.TryParse(right, out var b) && Math.Sign(a.CompareTo(b)) == expected);
    }

    [Fact]
    public void AProgramsArchiveIsTheSameEachTime()
    {
        var image = Path.Combine(_keys, "greeter");
        foreach (var (end, text) in new[] { ("", "elf"), (".manifest", "services = time\n"), (".sig", "record") })
            File.WriteAllText(image + end, text);
        var program = Packager.Program("x64", image, "greeter");
        Assert.Equal(program.Content, Packager.Program("x64", image, "greeter").Content);
        using var archive = new TarReader(new MemoryStream(program.Content));
        var names = new List<string>();
        while (archive.GetNextEntry() is { } entry)
        {
            Assert.Equal(TarEntryFormat.Ustar, entry.Format);
            names.Add(entry.Name);
        }

        Assert.Equal(["greeter", "greeter.manifest", "greeter.sig"], names);
    }

    private static string Line() => "file any 0 " + new string('a', 96) + " a\n";

    private string Header(string kind, string name, string version, string files) =>
        $"{Packager.FormatLine}\nalgorithm {Signer.AlgorithmName}\nkey {_key.Fingerprint}\nkind {kind}\nname {name}\nversion {version}\n{files}";

    private PackageHeader? Read(byte[] package, out byte[] contents, out string problem)
    {
        contents = [];
        problem = "it is not a package";
        if (package.Length < PackageHeader.PrefixBytes || !PackageHeader.TryReadPrefix(package.AsSpan(0, PackageHeader.PrefixBytes), out var length)
            || length > package.Length - PackageHeader.PrefixBytes)
            return null;
        contents = package[(PackageHeader.PrefixBytes + length)..];
        Assert.Equal((uint)length, BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(PackageHeader.PrefixBytes - 4)));
        return PackageHeader.Read(package.AsSpan(PackageHeader.PrefixBytes, length), _key, out problem);
    }
}
