using System.Text;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.PackageSubsystem;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.Analyzers.Persistence;
using DotKernel.Tests.Analyzers.Tls;
using DotKernel.TrustedRoots;
using Xunit;

namespace DotKernel.Tests.Analyzers.Packages;

/// <summary>Whom the system trusts (#93): the image's list and the owner's changes to it, through the FileSystem subsystem over memory.</summary>
[Collection(BlockCollection.Name)]
public sealed class TrustStoreTests : IDisposable
{
    private readonly PersistenceHarness _disk = new(ServiceRoles.AppFiles);
    private readonly TestAuthority _first = TestAuthority.Root("CN=First");
    private readonly TestAuthority _second = TestAuthority.Root("CN=Second");
    private readonly TestAuthority _sameName = TestAuthority.Root("CN=Second");
    private readonly TestAuthority _own = TestAuthority.Root("CN=Own");

    public void Dispose()
    {
        foreach (var each in new[] { _first, _second, _sameName, _own })
            each.Dispose();
    }

    [Fact]
    public void TheImagesListIsFoundByName()
    {
        var store = Boot();
        Assert.Equal((Status.Ok, KeyOf(_first)), Find(store, _first, 0));
        Assert.Equal(Status.NotFound, Find(store, _first, 1).Status);
        Assert.Equal(Status.Ok, Find(store, _second, 0).Status);
        Assert.Equal((Status.Ok, KeyOf(_sameName)), Find(store, _second, 1));
        Assert.Equal(Status.NotFound, Find(store, _own, 0).Status);
        Assert.Equal(Status.Ok, store.Find(DotKernel.Crypto.Sha256.Hash(_first.Certificate.SubjectName.RawData), 0, out var authority));
        Assert.Equal(1_700_000_000, authority!.LastIssue);
        Assert.Equal(_first.Certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256), authority.Fingerprint, ignoreCase: true);
        Assert.Equal("First", authority.Certificate.DisplayName);
        Assert.Empty(_disk.Names());                        // nothing is written for that
    }

    [Fact]
    public void TheOwnersChangesOutlastARestart()
    {
        var store = Boot();
        Assert.Equal(Status.Ok, Add(store, _own.Encoded));
        Assert.Equal(Status.AlreadyExists, Add(store, _own.Encoded));
        Assert.Equal(Status.Ok, store.SetTrusted(NumberOf(_first)[..8], false, out _));
        Assert.Equal(Status.AlreadyExists, store.SetTrusted(NumberOf(_first), false, out _));
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(Status.Ok, Find(store, _own, 0).Status);
            Assert.Equal(Status.NotFound, Find(store, _first, 0).Status);
            Assert.Equal(["Own True True", "First False False", "Second False True", "Second False True"], List(store));
            store = Boot();
        }

        Assert.Equal(Status.Ok, store.SetTrusted(NumberOf(_first), true, out _));
        Assert.Equal(Status.Ok, store.SetTrusted(NumberOf(_own), false, out _));
        store = Boot();
        Assert.Equal(Status.Ok, Find(store, _first, 0).Status);
        Assert.Equal(["First False True", "Second False True", "Second False True"], List(store));

        // Adding one of the image's that was removed gives it back.
        Assert.Equal(Status.Ok, store.SetTrusted(NumberOf(_first), false, out _));
        Assert.Equal(Status.Ok, Add(store, _first.Encoded));
        Assert.Equal(["First False True", "Second False True", "Second False True"], List(store));
    }

    [Fact]
    public void OnlyAnAuthoritysCertificateIsAdded()
    {
        var store = Boot();
        using var server = new TestAuthority.Request("CN=x") { Names = ["example.org"] }.Sign(_own);
        using var limited = new TestAuthority.Request("CN=Limited") { IsAuthority = true, More = [TestAuthority.Constraints([(2, "example.org"u8.ToArray())], [])] }.Sign(null);
        Assert.Equal(Status.InvalidArgument, Add(store, server.Encoded));
        Assert.Equal(Status.NotImplemented, Add(store, limited.Encoded));
        Assert.Equal(Status.InvalidArgument, Add(store, []));
        Assert.Equal(Status.InvalidArgument, Add(store, [1, 2, 3]));
        var text = _own.Certificate.ExportCertificatePem();
        Assert.Equal(Status.InvalidArgument, Add(store, Encoding.ASCII.GetBytes(text + "\n" + _first.Certificate.ExportCertificatePem())));
        Assert.Equal(3, List(store).Count);
        Assert.Equal(Status.Ok, Add(store, Encoding.ASCII.GetBytes("Own:\r\n" + text.Replace("\n", "\r\n", StringComparison.Ordinal))));
        Assert.Equal(4, List(store).Count);
        foreach (var number in new[] { "", "1234567", new string('0', 64) })
            Assert.Equal(Status.NotFound, store.SetTrusted(number, false, out _));
    }

    [Fact]
    public void WhenTheChangesCannotBeReadNobodyIsTrusted()
    {
        var store = Boot();
        Assert.Equal(Status.Ok, store.SetTrusted(NumberOf(_first), false, out _));
        var file = TrustStore.DirectoryName + "/changes.a";
        var bytes = _disk.Read(file);
        bytes[^1] ^= 1;
        _disk.Write(file, bytes);
        store = Boot();
        Assert.Equal(Status.DeviceError, Find(store, _first, 0).Status);
        Assert.Equal(Status.DeviceError, Find(store, _second, 0).Status);
        Assert.Equal(Status.DeviceError, Add(store, _own.Encoded));
        Assert.Equal(Status.DeviceError, store.At(0, out _, out _));
    }

    [Fact]
    public void ALossOfPowerLeavesTheOldOrTheNew()
    {
        for (var left = 0; left < 12; left++)
        {
            var disk = new PersistenceHarness(ServiceRoles.AppFiles);
            var store = Boot(disk);
            Assert.Equal(Status.Ok, store.SetTrusted(NumberOf(_first), false, out _));
            disk.Tree.Left = left;
            var status = store.SetTrusted(NumberOf(_second), false, out _);
            disk.Tree.Left = int.MaxValue;
            var expected = status == Status.Ok ? Status.NotFound : (Status?)null;
            store = Boot(disk);
            Assert.Equal(Status.NotFound, Find(store, _first, 0).Status);       // that was done before
            if (expected != null)
                Assert.Equal((Status.Ok, KeyOf(_sameName)), Find(store, _second, 0));
        }
    }

    [Fact]
    public void AListThatIsNotWholeIsRefused()
    {
        var list = MakeList();
        for (var length = 0; length < list.Length; length++)
        {
            var store = new TrustStore(_disk.With(ServiceRoles.AppFiles));
            Assert.False(store.Use(list[..length]));
            Assert.Empty(List(store));
        }

        Assert.False(new TrustStore(_disk.With(ServiceRoles.AppFiles)).Use([.. list, 0]));
    }

    private TrustStore Boot(PersistenceHarness? disk = null)
    {
        var store = new TrustStore((disk ?? _disk).With(ServiceRoles.AppFiles));
        Assert.True(store.Use(MakeList()));
        return store;
    }

    private byte[] MakeList() => RootsFile.Write([new Root("First", _first.Encoded, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000)), new Root("a", _second.Encoded, null), new Root("b", _sameName.Encoded, null)]);

    private static (Status Status, string Key) Find(TrustStore store, TestAuthority by, uint index)
    {
        var status = store.Find(DotKernel.Crypto.Sha256.Hash(by.Certificate.SubjectName.RawData), index, out var authority);
        return (status, Convert.ToHexString(authority?.Certificate.KeyInfo ?? []));
    }

    private static string KeyOf(TestAuthority of) => Convert.ToHexString(of.Certificate.PublicKey.ExportSubjectPublicKeyInfo());

    private static Status Add(TrustStore store, byte[] file)
    {
        var status = store.Add(file, out _, out var problem);
        Assert.Equal(status != Status.Ok, problem.Length != 0 && status != Status.Ok);
        return status;
    }

    private static List<string> List(TrustStore store)
    {
        var names = new List<string>();
        Status status;
        for (uint i = 0; (status = store.At(i, out var each, out var isTrusted)) == Status.Ok; i++)
            names.Add($"{each!.Certificate.DisplayName} {each.IsAdded} {isTrusted}");
        Assert.Equal(Status.NotFound, status);
        return names;
    }

    private static string NumberOf(TestAuthority of) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(of.Encoded));
}
