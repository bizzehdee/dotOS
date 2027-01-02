using System.Security.Cryptography;
using System.Text;
using DotOS.Abi;
using DotOS.Crypto;
using DotOS.Interfaces;
using DotOS.PackageSubsystem;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.Persistence;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>Repositories (#92) on the host: the index that <c>dk-sign</c> makes, and what Package remembers of each, through the FileSystem subsystem over memory.</summary>
[Collection(BlockCollection.Name)]
public sealed class RepositoryTests : IDisposable
{
    private const string Address = "https://example.org/packages/";
    private const long Now = 1_800_000_000;

    private readonly string _keys = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"repository-keys-{Guid.NewGuid():N}")).FullName;
    private readonly P384PublicKey _key;
    private readonly ECDsa _private;
    private readonly PersistenceHarness _disk = new(ServiceRoles.AppFiles);

    public RepositoryTests()
    {
        Signer.EnsureKey(_keys);
        _private = Signer.LoadPrivateKey(_keys);
        _key = P384PublicKey.FromPem(File.ReadAllText(Path.Combine(_keys, Signer.PublicKeyFile)))!;
    }

    public void Dispose()
    {
        _private.Dispose();
        Directory.Delete(_keys, recursive: true);
    }

    [Fact]
    public void AnIndexHasTheNewestOfEachPackage()
    {
        var old = Pack("App", "greeter", "1.9.0");
        var greeter = Pack("App", "greeter", "1.10.0");
        var driver = Pack("Driver", "greeter", "0.1.0");
        var index = Read(Packager.Index("main", 7, DateTimeOffset.FromUnixTimeSeconds(Now), new Dictionary<string, byte[]> { ["c"] = greeter, ["a"] = old, ["b.dkpkg"] = driver }, _keys));
        Assert.Equal(("main", 7UL, Now), (index.Name, index.Number, index.Expires));
        Assert.Equal(["App greeter 1.10.0 c", "Driver greeter 0.1.0 b.dkpkg"], index.Packages.Select(each => $"{each.Kind} {each.Name} {each.Version} {each.File}").Order());
        Assert.Equal((ulong)greeter.Length, index.Find("App", "greeter")!.Length);
        Assert.Null(index.Find("App", "other"));

        // It stands for that package alone, also when the same key signed another by the same name and version.
        var offered = index.Find("App", "greeter")!;
        Assert.True(offered.Is(Header(greeter)));
        Assert.False(offered.Is(Header(old)));
        Assert.False(offered.Is(Header(driver)));
        Assert.False(offered.Is(Header(Pack("App", "greeter", "1.10.0", "other"))));
    }

    [Fact]
    public void ADebugBuildIsInNoRepository()
    {
        var packages = new Dictionary<string, byte[]> { ["a"] = Packager.Pack("App", "greeter", "1.0.0", [], _keys, isDebugBuild: true) };
        var problem = Assert.Throws<InvalidDataException>(() => Packager.Index("main", 7, DateTimeOffset.FromUnixTimeSeconds(Now), packages, _keys));
        Assert.Contains("debug build", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnyChangeOfAnIndexIsRefused()
    {
        var good = Index();
        Read(good);
        for (var i = 0; i < good.Length; i++)
        {
            var changed = good.ToArray();
            changed[i] ^= 1;
            Assert.Null(RepositoryIndex.Read(changed, _key, out var problem));
            Assert.NotEmpty(problem);
            Assert.Null(RepositoryIndex.Read(good.AsSpan(0, i), _key, out _));
        }

        Assert.Null(RepositoryIndex.Read([.. good, (byte)'\n'], _key, out _));
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.Null(RepositoryIndex.Read(Packager.SignText(Text(), other), _key, out _));
    }

    [Fact]
    public void ASignedPackageIsNoIndexNorTheOtherWayRound()
    {
        var package = Pack("App", "greeter", "1.0.0");
        var text = package.AsSpan(12, BitConverter.ToInt32(package, 8));
        Assert.NotNull(PackageHeader.Read(text, _key, out _));
        Assert.Null(RepositoryIndex.Read(text, _key, out _));
        Assert.Null(PackageHeader.Read(Index(), _key, out _));
    }

    [Theory]
    [InlineData("name main", "name ../up")]
    [InlineData("name main", "name")]
    [InlineData("number 7", "number 07")]
    [InlineData("number 7", "number -7")]
    [InlineData("number 7", "number 1234567890")]
    [InlineData("expires 1", "expires x")]
    [InlineData("package App", "package Kernel")]
    [InlineData("greeter 1.0.0", "greeter 1.0")]
    [InlineData("greeter 1.0.0", "Greeter 1.0.0")]
    [InlineData(" 100 ", " 0 ")]
    [InlineData(" 100 ", " 999999999 ")]
    [InlineData("0000 file", "000 file")]
    [InlineData(" file.dkpkg", " ../file.dkpkg")]
    [InlineData(" file.dkpkg", " https://other.example/file")]
    [InlineData(" file.dkpkg", "")]
    [InlineData("package App", "packages App")]
    public void WhatIsSignedAndWrongIsRefused(string from, string to)
    {
        Read(Packager.SignText(Text(), _private));
        Assert.Contains(from, Text(), StringComparison.Ordinal);
        Assert.Null(RepositoryIndex.Read(Packager.SignText(Text().Replace(from, to, StringComparison.Ordinal), _private), _key, out var problem));
        Assert.NotEmpty(problem);
    }

    [Fact]
    public void TheToolRefusesWhatIsNoPackageOfItsKey()
    {
        var good = Pack("App", "greeter", "1.0.0");
        var other = Directory.CreateDirectory(Path.Combine(_keys, "other")).FullName;
        Signer.EnsureKey(other);
        foreach (var bad in new[] { [], new byte[100], good[..20], Packager.Pack("App", "greeter", "1.0.0", [], other) })
            Assert.Throws<InvalidDataException>(() => Packager.Index("main", 1, DateTimeOffset.UtcNow, new Dictionary<string, byte[]> { ["a"] = bad }, _keys));
    }

    [Theory]
    [InlineData("Main", "a.dkpkg")]
    [InlineData("", "a.dkpkg")]
    [InlineData("main\n", "a.dkpkg")]
    [InlineData("main", "my package.dkpkg")]
    [InlineData("main", ".dkpkg")]
    public void TheToolRefusesNamesThatTheSystemWould(string name, string file) =>
        Assert.Throws<InvalidDataException>(() => Packager.Index(name, 1, DateTimeOffset.UtcNow, new Dictionary<string, byte[]> { [file] = Pack("App", "greeter", "1.0.0") }, _keys));

    [Theory]
    [InlineData("https://example.org", "https://example.org/")]
    [InlineData("https://example.org:4430/a/b/", "https://example.org:4430/a/b/")]
    [InlineData("http://example.org/", null)]
    [InlineData("example.org", null)]
    [InlineData("https:///x", null)]
    [InlineData("https://", null)]
    [InlineData("", null)]
    [InlineData("https://example.org/a b", null)]
    [InlineData("https://example.org/a\n", null)]
    [InlineData("https://example.org/?a", null)]
    [InlineData("https://user@example.org/", null)]
    [InlineData("https://example.org\\x", null)]
    public void OnlyAddressesOfDirectoriesOverHttpsAreAdded(string address, string? kept)
    {
        var status = new RepositoryList(Files()).Add(address, out var added);
        Assert.Equal(kept == null ? Status.InvalidArgument : Status.Ok, status);
        if (kept != null)
            Assert.Equal(kept, added);
    }

    [Fact]
    public void TheListOutlastsARestart()
    {
        var list = new RepositoryList(Files());
        Assert.Equal(Status.NotFound, list.At(0, out _));
        Assert.Equal(Status.Ok, list.Add(Address, out _));
        Assert.Equal(Status.AlreadyExists, list.Add(Address[..^1], out _));
        Assert.Equal(Status.Ok, list.Add("https://second.example", out _));
        Assert.Equal(Status.Ok, list.Accept(Address, Index(7), Now, out _));
        list = new RepositoryList(Files());
        Assert.Equal([$"{Address} main 7", "https://second.example/  0"], All(list));
        Assert.Equal(Status.NotFound, list.Remove("https://third.example"));
        Assert.Equal(Status.Ok, list.Remove(Address[..^1]));
        Assert.Equal(["https://second.example/  0"], All(new RepositoryList(Files())));
        for (var i = 1; i < 16; i++)
            Assert.Equal(Status.Ok, list.Add($"https://n{i}.example", out _));
        Assert.Equal(Status.QuotaExceeded, list.Add("https://last.example", out _));
    }

    [Fact]
    public void OnlyThePresentIndexOfTheSameRepositoryIsTaken()
    {
        var list = new RepositoryList(Files());
        Assert.Equal(Status.Ok, list.Add(Address, out _));
        Assert.Equal(Status.NotFound, list.Accept("https://other.example/", Index(7), Now, out _));
        Assert.Equal(Status.WouldBlock, list.Accept(Address, Index(7), 0, out _));
        Assert.Equal(Status.TimedOut, list.Accept(Address, Index(7), Now + 101, out _));
        Assert.Equal([$"{Address}  0"], All(list));         // none of them counted
        Assert.Equal(Status.Ok, list.Accept(Address, Index(7), Now + 100, out _));
        Assert.Equal(Status.Ok, list.Accept(Address, Index(7), Now, out var problem));
        Assert.Empty(problem);
        Assert.Equal(Status.MissingRights, list.Accept(Address, Index(8, "testing"), Now, out _));
        // Also after a restart.
        list = new RepositoryList(Files());
        Assert.Equal(Status.MissingRights, list.Accept(Address, Index(6), Now, out problem));
        Assert.Equal("its index is an older one: number 6, after 7", problem);
        Assert.Equal(Status.Ok, list.Accept(Address, Index(9), Now, out _));
        Assert.Equal(Status.MissingRights, list.Accept(Address, Index(8), Now, out _));
    }

    [Fact]
    public void ADamagedListIsNotAnEmptyOne()
    {
        var list = new RepositoryList(Files());
        Assert.Equal(Status.Ok, list.Add(Address, out _));
        var file = RepositoryList.DirectoryName + "/list.a";
        var bytes = _disk.Read(file);
        bytes[^1] ^= 1;
        _disk.Write(file, bytes);
        list = new RepositoryList(Files());
        Assert.Equal(Status.DeviceError, list.At(0, out _));
        Assert.Equal(Status.DeviceError, list.Add(Address, out _));
        Assert.Equal(Status.DeviceError, list.Accept(Address, Index(7), Now, out _));
    }

    [Fact]
    public void ALossOfPowerLeavesTheOldNumberOrTheNew()
    {
        var seen = new HashSet<string>();
        for (var cut = 0; cut < 12; cut++)
        {
            var disk = new PersistenceHarness(ServiceRoles.AppFiles);
            var list = new RepositoryList(disk.With(ServiceRoles.AppFiles));
            Assert.Equal(Status.Ok, list.Add(Address, out _));
            Assert.Equal(Status.Ok, list.Accept(Address, Index(7), Now, out _));
            disk.Tree.Left = cut;
            var status = list.Accept(Address, Index(8), Now, out _);
            disk.Tree.Left = int.MaxValue;
            var found = Assert.Single(All(new RepositoryList(disk.With(ServiceRoles.AppFiles))));
            Assert.Contains(found, new[] { Address + " main 7", Address + " main 8" });
            if (status == Status.Ok)
                Assert.EndsWith("8", found);
            seen.Add(found);
        }

        Assert.Equal(2, seen.Count);
    }

    private OpenedDirectory Files() => _disk.With(ServiceRoles.AppFiles);

    private static List<string> All(RepositoryList list)
    {
        var all = new List<string>();
        for (uint i = 0; list.At(i, out var each) == Status.Ok; i++)
            all.Add($"{each!.Address} {each.Name} {each.Number}");
        return all;
    }

    private RepositoryIndex Read(byte[] text)
    {
        var index = RepositoryIndex.Read(text, _key, out var problem);
        Assert.Equal("", problem);
        return index!;
    }

    private RepositoryIndex Index(uint number, string name = "main") => Read(Packager.Index(name, number, DateTimeOffset.FromUnixTimeSeconds(Now + 100), new Dictionary<string, byte[]>(), _keys));

    private byte[] Index() => Packager.SignText(Text(), _private);

    private string Text() =>
        $"dotos-repository 1\nalgorithm ecdsa-p384-sha384\nkey {_key.Fingerprint}\nname main\nnumber 7\nexpires {Now}\npackage App greeter 1.0.0 100 {new string('0', 96)} file.dkpkg\n";

    private PackageHeader Header(byte[] package) => PackageHeader.Read(package.AsSpan(12, BitConverter.ToInt32(package, 8)), _key, out _)!;

    private byte[] Pack(string kind, string name, string version, string content = "content") =>
        Packager.Pack(kind, name, version, [new PackagedFile("any", "resources/words.txt", Encoding.ASCII.GetBytes(content))], _keys);
}
