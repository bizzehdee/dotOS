using System.Security.Cryptography;
using System.Text;
using DotOS.Abi;
using DotOS.Crypto;
using DotOS.Drivers.Fs.Fat32;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.PackageSubsystem;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.FileSystem;
using DotOS.Tests.Analyzers.FileSystem.Fat;
using DotOS.Tests.Analyzers.Persistence;
using DotOS.Tests.TestFileSystem;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>
/// The two systems of a boot partition (#166): what <c>/EFI/BOOT</c> names is a whole system at any moment, with a loss of power at every change and, over FAT32, with what a disk had
/// written by then.
/// </summary>
[Collection(BlockCollection.Name)]
public sealed class SystemStoreTests : IDisposable
{
    private static readonly (string Architecture, string Loader, string Directory)[] s_all =
        [("x64", "BOOTX64.EFI", "x86-64"), ("arm64", "BOOTAA64.EFI", "aarch64"), ("riscv64", "BOOTRISCV64.EFI", "riscv64")];

    private readonly string _directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"systems-{Guid.NewGuid():N}")).FullName;
    private readonly P384PublicKey _key;

    public SystemStoreTests()
    {
        Signer.EnsureKey(_directory);
        _key = P384PublicKey.FromPem(File.ReadAllText(Path.Combine(_directory, Signer.PublicKeyFile)))!;
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ASystemIsInstalledUpdatedAndRolledBack()
    {
        var disk = Disk();
        var store = Store(disk);
        Assert.Equal((Status.Ok, "", false, ""), Look(store));
        Assert.Equal(Status.NotFound, store.Rollback(out _));
        Assert.Equal((Status.Ok, ""), Install(disk, store, Pack("1.0.0")));
        Assert.Equal((Status.Ok, "1.0.0", true, ""), Look(store));
        Assert.Equal("1.0.0", Starts(disk.All, "BOOT"));
        Assert.Equal("image", Starts(disk.All, "PREVIOUS"));
        // What was there without a package stays, and the notices come with it.
        Assert.Equal([7], disk.Read("dotOS/secure-boot.cer"));
        Assert.Equal("a licence"u8.ToArray(), disk.Read("BOOT/limine-license"));

        Assert.Equal((Status.AlreadyExists, "1.0.0 is installed"), Install(disk, store, Pack("1.0.0")));
        Assert.Equal((Status.AlreadyExists, "1.0.0 is installed"), Install(disk, store, Pack("0.9.0")));
        Assert.Equal((Status.Ok, ""), Install(disk, store, Pack("1.1.0")));
        Assert.Equal(("1.1.0", "1.0.0"), (Starts(disk.All, "BOOT"), Starts(disk.All, "PREVIOUS")));
        Assert.Equal(["1.0.0", "1.1.0", "secure-boot.cer"], Names(disk.All, "/EFI/dotOS"));

        Assert.Equal(Status.Ok, store.Rollback(out var version));
        Assert.Equal("1.0.0", version);
        Assert.Equal((Status.Ok, "1.0.0", true, "1.1.0"), Look(Store(disk)));
        Assert.Equal(("1.0.0", "1.1.0"), (Starts(disk.All, "BOOT"), Starts(disk.All, "PREVIOUS")));
        // The one that was gone back from can come again, although its directory is there.
        Assert.Equal((Status.Ok, ""), Install(disk, store, Pack("1.1.0")));
        Assert.Equal(("1.1.0", "1.0.0"), (Starts(disk.All, "BOOT"), Starts(disk.All, "PREVIOUS")));
    }

    [Fact]
    public void WhatIsNotForThisDiskIsRefusedAndChangesNothing()
    {
        var disk = Disk();
        var store = Store(disk);
        Assert.Equal((Status.Ok, ""), Install(disk, store, Pack("1.0.0")));
        var before = Tree(disk.All);
        foreach (var missing in new[] { "x64", "arm64" })
            Assert.Equal((Status.NotImplemented, $"it has no system for {missing}, which this disk starts"), Install(disk, store, Pack("2.0.0", file => file.Architecture != missing)));
        foreach (var missing in new[] { "loader.efi", "kernel.elf", "initrd.tar" })
            Assert.Equal(Status.NotImplemented, Install(disk, store, Pack("2.0.0", file => file.Path != missing)).Item1);
        Assert.Equal((Status.InvalidArgument, "it has no limine.conf"), Install(disk, store, Pack("2.0.0", file => file.Path != "limine.conf")));
        // One whose limine.conf names another's files.
        var other = Files("2.0.0").Select(file => file.Path == "limine.conf" ? file with { Content = Config("2.0.1", ["x64", "arm64"]) } : file).ToArray();
        Assert.Equal((Status.InvalidArgument, "its limine.conf does not name the files of 2.0.0"), Install(disk, store, Packager.Pack("System", "dotos", "2.0.0", other, _directory)));
        Assert.Equal(before, Tree(disk.All));
        Assert.Equal(Status.NotImplemented, new SystemStore(null, _key).Look(out _, out _, out _));
        Assert.Equal(Status.NotImplemented, new SystemStore(null, _key).Rollback(out _));
        Assert.Equal((Status.NotImplemented, "this machine does not start from the system volume"), Install(disk, new SystemStore(null, _key), Pack("2.0.0")));
        // riscv64 is in the package and its loader not on the disk.
        Assert.Equal((Status.Ok, ""), Install(disk, store, Pack("2.0.0")));
        Assert.Equal(["aarch64", "x86-64"], Names(disk.All, "/EFI/dotOS/2.0.0"));
    }

    [Fact]
    public void APackageChangedInAnyByteIsRefusedAndBothSystemsStay()
    {
        var disk = Disk();
        var store = Store(disk);
        Assert.Equal((Status.Ok, ""), Install(disk, store, Pack("1.0.0")));
        var package = Pack("2.0.0", file => file.Architecture != "riscv64");
        var contents = package.AsSpan().LastIndexOf("signature "u8);
        var before = Tree(disk.All);
        for (var i = contents; i < package.Length; i += i < contents + 200 ? 1 : 97)
        {
            var changed = (byte[])package.Clone();
            changed[i] ^= 1;
            Assert.NotEqual(Status.Ok, Install(disk, store, changed).Item1);
        }

        Assert.Equal(before, Tree(disk.All));
    }

    [Fact]
    public void AFullDiskKeepsTheCurrentSystem()
    {
        var refused = 0;
        foreach (var free in new ulong[] { 0, 500, 3_000, 9_000, 12_000, 20_000, 40_000 })
        {
            var disk = new PersistenceHarness(ServiceRoles.Firmware, 13_000 + free);
            Fill(disk.All);
            var store = Store(disk);
            var (status, problem) = Install(disk, store, Pack("1.0.0"));
            Assert.Equal(status == Status.Ok ? "1.0.0" : "image", Starts(disk.All, "BOOT"));
            if (status == Status.Ok)
                continue;
            refused++;
            Assert.Equal((Status.NoSpace, "there is no room for it, and there is only the current system now"), (status, problem));
            Assert.Equal((Status.Ok, "", false, ""), Look(store));
            Assert.Equal(["image", "secure-boot.cer"], Names(disk.All, "/EFI/dotOS"));
        }

        Assert.InRange(refused, 2, 6);
    }

    [Fact]
    public void ALossOfPowerAtAnyChangeLeavesAWholeSystem()
    {
        Cut(_ => { }, "image", "1.0.0", (disk, store) => Install(disk, store, Pack("1.0.0")).Item1);
        Cut(disk => Install(disk, Store(disk), Pack("1.0.0")), "1.0.0", "1.1.0", (disk, store) => Install(disk, store, Pack("1.1.0")).Item1);
        Cut(disk => Install(disk, Store(disk), Pack("1.0.0")), "1.0.0", "image", (_, store) => store.Rollback(out string _));
    }

    private void Cut(Action<PersistenceHarness> before, string old, string next, Func<PersistenceHarness, SystemStore, Status> change)
    {
        for (var cut = 0; ; cut++)
        {
            var disk = Disk();
            before(disk);
            disk.Tree.Left = cut;
            var status = change(disk, Store(disk));
            disk.Tree.Left = int.MaxValue;
            var starts = Starts(disk.All, "BOOT");
            Assert.True(starts == next || (status != Status.Ok && starts == old), $"cut {cut}: {status}, but {starts}");
            // What is offered as the other one is whole, too; and then a new one can come.
            var store = Store(disk);
            if (Look(store) is (_, _, true, _))
                Assert.Contains(Starts(disk.All, "PREVIOUS"), new[] { old, next, "image" });
            Assert.Equal((Status.Ok, ""), Install(disk, store, Pack("9.0.0")));
            Assert.Equal(("9.0.0", starts), (Starts(disk.All, "BOOT"), Starts(disk.All, "PREVIOUS")));
            Assert.Equal(3, Names(disk.All, "/EFI/dotOS").Count);
            if (status == Status.Ok)
                break;
            Assert.True(cut < 200);
        }
    }

    /// <summary>The same over FAT32, whose writes reach the disk in an order of the disk's own. After each change any of them may be missing.</summary>
    [Fact]
    public async Task WhateverADiskHadWrittenTheFirmwareFindsAWholeSystem()
    {
        using var tools = new FatTools();
        var random = new Random(166);
        var seen = new HashSet<string>();
        for (var round = 0; round < 6; round++)
        {
            using var model = new ModelVolume(await tools.FormatAsync(2048, "-s", "1"), isRecording: true);
            var volume = FatVolume.Open(model.Open(), _ => { }, out _)!;
            var files = new FileSystemHarness();
            files.Mount(new Watched(volume, () =>
            {
                for (var cut = 0; _isWatching && cut < 2; cut++)
                {
                    using var left = new ModelVolume(model.AfterPowerCut(random));
                    var again = new FileSystemHarness();
                    again.Mount(FatVolume.Open(left.Open(), _ => { }, out _)!);
                    seen.Add(Starts(again.Directory(ServiceRoles.Admin), "BOOT"));
                }
            }));
            files.Mount(new MemoryTree(1_000_000), "Volumes", "other");
            var all = files.Directory(ServiceRoles.Admin);
            Fill(all);
            Assert.Equal(Status.Ok, all.Flush());
            var store = new SystemStore(files.Directory(ServiceRoles.Firmware), _key);
            _isWatching = true;
            Assert.Equal((Status.Ok, ""), Install(all, store, Pack("1.0.0")));
            Assert.Equal((Status.Ok, ""), Install(all, store, Pack("1.1.0")));
            Assert.Equal(Status.Ok, store.Rollback(out _));
            _isWatching = false;
            Assert.Equal(("1.0.0", "1.1.0"), (Starts(all, "BOOT"), Starts(all, "PREVIOUS")));
        }

        Assert.Equal(["1.0.0", "1.1.0", "image"], seen.Order(StringComparer.Ordinal));
    }

    /// <summary><c>dk-sign system</c> makes what the store takes, and the image's <c>limine.conf</c> becomes that of the version.</summary>
    [Fact]
    public void TheToolMakesWhatIsInstalled()
    {
        SecureBoot.EnsureKey(_directory);
        var esp = Path.Combine(_directory, "esp");
        Directory.CreateDirectory(Path.Combine(esp, "EFI", "BOOT"));
        File.WriteAllText(Path.Combine(esp, "EFI", "BOOT", "LIMINE-LICENSE"), "a licence");
        foreach (var (_, loader, directory) in s_all.Take(2))
        {
            // Not a loader, but with what the seal looks for in one.
            File.WriteAllBytes(Path.Combine(esp, "EFI", "BOOT", loader), SecureBootTests.SmallProgram());
            File.AppendAllText(Path.Combine(esp, "EFI", "BOOT", loader), "++CONFIG_B2SUM_SIGNATURE++" + new string('0', 128));
            Directory.CreateDirectory(Path.Combine(esp, "EFI", "dotOS", "image", directory));
            File.WriteAllText(Path.Combine(esp, "EFI", "dotOS", "image", directory, "kernel.elf"), "kernel " + directory);
            File.WriteAllText(Path.Combine(esp, "EFI", "dotOS", "image", directory, "initrd.tar"), "initrd " + directory);
        }

        var config = Encoding.UTF8.GetString(Config("image", ["x64", "arm64"])) + "    path: boot():/EFI/PREVIOUS/BOOTX64.EFI\n";
        Assert.Throws<InvalidDataException>(() => Packager.System("1.0", esp, config, _directory));
        var package = Packager.System("1.0.0", esp, config, _directory);
        var disk = Disk();
        Assert.Equal((Status.Ok, ""), Install(disk, Store(disk), package));
        Assert.Equal("kernel x86-64", Encoding.UTF8.GetString(disk.Read("dotOS/1.0.0/x86-64/kernel.elf")));
        var installed = Encoding.UTF8.GetString(disk.Read("BOOT/limine.conf"));
        Assert.Contains("boot():/EFI/dotOS/1.0.0/aarch64/initrd.tar#" + SecureBoot.Blake2bHex("initrd aarch64"u8), installed, StringComparison.Ordinal);
        Assert.Contains("boot():/EFI/PREVIOUS/BOOTX64.EFI\n", installed, StringComparison.Ordinal);
        Assert.Contains(SecureBoot.Blake2bHex(disk.Read("BOOT/limine.conf")), Encoding.Latin1.GetString(disk.Read("BOOT/BOOTX64.EFI")), StringComparison.Ordinal);
    }

    private bool _isWatching;

    private SystemStore Store(PersistenceHarness disk) => new(disk.With(ServiceRoles.Firmware), _key);

    private static (Status, string, bool, string) Look(SystemStore store) => (store.Look(out var version, out var hasPrevious, out var previous), version, hasPrevious, previous);

    private (Status, string) Install(PersistenceHarness disk, SystemStore store, byte[] package) => Install(disk.All, store, package);

    private (Status, string) Install(OpenedDirectory on, SystemStore store, byte[] package)
    {
        // On another volume, whose writes are not cut short.
        Assert.Equal(Status.Ok, on.OpenFile("/Volumes/other/it.dkpkg", FileRights.Read | FileRights.Write, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write(package));
        var status = PackageReader.Open(file, _key, out var header, out var contents, out var problem);
        if (status == Status.Ok)
            status = store.Install(file, header!, contents, out problem);
        file.Close();
        Assert.Equal(Status.Ok, on.Remove("/Volumes/other/it.dkpkg"));
        return (status, problem);
    }

    private byte[] Pack(string version, Func<PackagedFile, bool>? isIn = null) =>
        Packager.Pack("System", "dotos", version, Files(version).Where(file => isIn?.Invoke(file) ?? true).ToArray(), _directory);

    private static PackagedFile[] Files(string version) =>
    [
        new("any", "limine.conf", Config(version, s_all.Select(platform => platform.Architecture))), new("any", "notices/limine-license", "a licence"u8.ToArray()),
        .. s_all.SelectMany(platform => (PackagedFile[])
        [
            new(platform.Architecture, "loader.efi", Content(version, platform.Loader)), new(platform.Architecture, "kernel.elf", Content(version, platform.Directory + "/kernel.elf")),
            new(platform.Architecture, "initrd.tar", Content(version, platform.Directory + "/initrd.tar")),
        ]),
    ];

    // Of several clusters, and different in each.
    private static byte[] Content(string version, string path)
    {
        var bytes = new byte[2000];
        new Random(BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(version + "/" + path)))).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Config(string version, IEnumerable<string> architectures) => Encoding.UTF8.GetBytes("timeout: 0\n" + string.Concat(s_all.Where(platform => architectures.Contains(platform.Architecture))
        .Select(platform => $"/dotOS\n    path: boot():/EFI/dotOS/{version}/{platform.Directory}/kernel.elf\n    module_path: boot():/EFI/dotOS/{version}/{platform.Directory}/initrd.tar\n")));

    private static PersistenceHarness Disk()
    {
        var disk = new PersistenceHarness(ServiceRoles.Firmware);
        Fill(disk.All);
        return disk;
    }

    // As an image is: two architectures, and no package.
    private static void Fill(OpenedDirectory all)
    {
        foreach (var directory in new[] { "/EFI", "/EFI/BOOT", "/EFI/PREVIOUS", "/EFI/dotOS", "/EFI/dotOS/image", "/EFI/dotOS/image/x86-64", "/EFI/dotOS/image/aarch64" })
            Assert.Equal(Status.Ok, all.MakeDirectory(directory));
        Put("/EFI/BOOT/limine.conf", Config("image", ["x64", "arm64"]));
        Put("/EFI/dotOS/secure-boot.cer", [7]);
        foreach (var (_, loader, directory) in s_all.Take(2))
        {
            Put("/EFI/BOOT/" + loader, Content("image", loader));
            foreach (var name in new[] { "kernel.elf", "initrd.tar" })
                Put($"/EFI/dotOS/image/{directory}/{name}", Content("image", directory + "/" + name));
        }

        void Put(string path, byte[] bytes)
        {
            Assert.Equal(Status.Ok, all.OpenFile(path, FileRights.Write, FileCreation.Always, out var file));
            Assert.Equal(Status.Ok, file.Write(bytes));
            file.Close();
        }
    }

    // What the firmware would start from there: a version whose every file is what it was.
    private static string Starts(OpenedDirectory all, string place)
    {
        var config = Get(all, $"/EFI/{place}/limine.conf");
        var text = Encoding.UTF8.GetString(config);
        var version = text.Split("/EFI/dotOS/")[1].Split('/')[0];
        Assert.Equal(Config(version, version == "image" ? ["x64", "arm64"] : s_all.Select(platform => platform.Architecture)), config);
        foreach (var (_, loader, directory) in s_all.Take(2))
        {
            Assert.Equal(Content(version, loader), Get(all, $"/EFI/{place}/{loader}"));
            foreach (var name in new[] { "kernel.elf", "initrd.tar" })
                Assert.Equal(Content(version, directory + "/" + name), Get(all, $"/EFI/dotOS/{version}/{directory}/{name}"));
        }

        return version;
    }

    private static byte[] Get(OpenedDirectory all, string path)
    {
        Assert.True(all.OpenFile(path, FileRights.Read, FileCreation.Never, out var file) == Status.Ok, path + " is not there");
        Assert.Equal(Status.Ok, file.Length(out var length));
        var bytes = new byte[length];
        Assert.Equal(Status.Ok, file.Read(bytes, out var read));
        Assert.Equal(bytes.Length, read);
        file.Close();
        return bytes;
    }

    private static List<string> Names(OpenedDirectory all, string path)
    {
        var names = new List<string>();
        Assert.Equal(Status.Ok, all.OpenDirectory(path, FileRights.Read, out var directory));
        ulong position = 0;
        while (directory.Next(ref position, out var entry) == Status.Ok)
            names.Add(entry.Name);
        directory.Close();
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private static string Tree(OpenedDirectory all)
    {
        var text = new StringBuilder();
        Add("/EFI");
        return text.ToString();

        void Add(string path)
        {
            foreach (var name in Names(all, path))
            {
                Assert.Equal(Status.Ok, all.Stat(path + "/" + name, out var entry));
                text.Append(path).Append('/').Append(name).Append(' ').AppendLine(entry.IsDirectory ? "" : Convert.ToHexString(SHA256.HashData(Get(all, path + "/" + name))));
                if (entry.IsDirectory)
                    Add(path + "/" + name);
            }
        }
    }

    /// <summary>A driver, with something to do after each change.</summary>
    private sealed class Watched(IFileSystemDriver inner, Action changed) : IFileSystemDriver
    {
        public Status Describe(out string format, out string label, out ulong totalBytes, out ulong freeBytes, out uint maxBytes, out bool isReadOnly) =>
            inner.Describe(out format, out label, out totalBytes, out freeBytes, out maxBytes, out isReadOnly);

        public Status Lookup(ulong directory, string name, out ulong node) => inner.Lookup(directory, name, out node);

        public Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node) => After(inner.Create(directory, name, isDirectory, time, out node));

        public Status Release(ulong node) => inner.Release(node);

        public Status GetAttributes(ulong node, out bool isDirectory, out ulong length, out ulong created, out ulong modified) =>
            inner.GetAttributes(node, out isDirectory, out length, out created, out modified);

        public Status Read(ulong node, ulong offset, uint count, MemoryObject buffer, out MemoryObject filled, out uint read) => inner.Read(node, offset, count, buffer, out filled, out read);

        public Status Write(ulong node, ulong offset, uint count, MemoryObject buffer, ulong time, out MemoryObject returned, out ulong writtenAt) =>
            After(inner.Write(node, offset, count, buffer, time, out returned, out writtenAt));

        public Status SetLength(ulong node, ulong length, ulong time) => After(inner.SetLength(node, length, time));

        public Status ReadDirectory(ulong node, ulong position, out ulong next, out string name, out bool isDirectory, out ulong length, out ulong modified) =>
            inner.ReadDirectory(node, position, out next, out name, out isDirectory, out length, out modified);

        public Status Remove(ulong directory, string name) => After(inner.Remove(directory, name));

        public Status Rename(ulong directory, string name, ulong newDirectory, string newName) => After(inner.Rename(directory, name, newDirectory, newName));

        public Status Exchange(ulong directory, string name, string otherName) => After(inner.Exchange(directory, name, otherName));

        public Status Flush() => After(inner.Flush());

        private Status After(Status status)
        {
            // The driver itself writes after a while, which may be now.
            if (inner is FatVolume volume)
                volume.WriteBack();
            changed();
            return status;
        }
    }
}
