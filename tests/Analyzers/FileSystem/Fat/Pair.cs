using DotOS.Abi;
using DotOS.Drivers.Fs.Fat32;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers.FileSystem.Fat;

/// <summary>The driver and a model, <see cref="MemoryTree"/>, which get the same requests and must give the same answers.</summary>
internal sealed class Pair
{
    private static readonly string[] Names =
    [
        "a", "B", "README", "notes.txt", "Notes.Txt", "a longer name.text", "UPPER.EXT", "x.y.z", ".hidden", "with space", "longname one.dat", "longname two.dat",
        "longname three.dat", "longname four.dat", "longname five.dat", "longname six.dat", "exactly 13 ch", "\u00e9t\u00e9.txt", "\u0436\u0443\u043a", new string('n', 200), "a+b=[c].d;e", "~1",
    ];

    private readonly List<Opened> _opened = [];
    private byte _tag;

    public Pair(FatVolume volume)
    {
        Volume = volume;
        Model = new MemoryTree(ulong.MaxValue / 4);
    }

    public FatVolume Volume { get; private set; }

    public MemoryTree Model { get; }

    public int Refused { get; private set; }

    public int Exchanged { get; private set; }

    public ulong Time { get; private set; } = 1_700_000_000_000_000_000;

    /// <summary>One more request, of any kind. False when either gave an error that the other did not, which only a full volume may.</summary>
    public void Step(Random random, bool canBeFull = false, int mostBytes = 20_000)
    {
        Time += 2_000_000_000;
        var directory = Pick(random, isDirectory: true);
        switch (random.Next(13))
        {
            case 0 or 1:
                Create(random, directory, isDirectory: false, canBeFull);
                break;
            case 2:
                Create(random, directory, isDirectory: true, canBeFull);
                break;
            case 3:
            {
                var name = Pick(random);
                Same(Model.Remove(directory.Model, name), Volume.Remove(directory.Fat, name), $"remove {name}");
                break;
            }

            case 4:
            {
                var (name, newName) = (Pick(random), Pick(random));
                var into = Pick(random, isDirectory: true);
                Same(() => Model.Rename(directory.Model, name, into.Model, newName), () => Volume.Rename(directory.Fat, name, into.Fat, newName), $"rename {name} to {newName}", canBeFull);
                break;
            }

            case 12:
            {
                var (name, other) = (Pick(random), Pick(random));
                var status = Volume.Exchange(directory.Fat, name, other);
                // Only the driver knows what is in one sector.
                if (status != Status.NotImplemented)
                    Same(Model.Exchange(directory.Model, name, other), status, $"exchange {name} and {other}");
                Exchanged += status == Status.Ok && name != other ? 1 : 0;
                break;
            }

            case 5 or 6:
            {
                var name = Pick(random);
                ulong model = 0, fat = 0;
                if (Same(Model.Lookup(directory.Model, name, out model), Volume.Lookup(directory.Fat, name, out fat), $"look up {name}") == Status.Ok)
                    Hold(model, fat, random);
                break;
            }

            case 7:
                if (_opened.Count != 0)
                    Close(random.Next(_opened.Count));
                break;
            case 8 when Pick(random, isDirectory: false) is { } file:
            {
                Model.GetAttributes(file.Model, out _, out var now, out _, out _);
                var length = random.Next(3) == 0 ? 0 : (ulong)random.Next((int)now + mostBytes);
                Same(() => Model.SetLength(file.Model, length, Time), () => Volume.SetLength(file.Fat, length, Time), $"set length {length}", canBeFull);
                break;
            }

            case > 8 when Pick(random, isDirectory: false) is { } file:
                Write(random, file, canBeFull, mostBytes);
                break;
        }
    }

    /// <summary>Everything is the same on both, and what the driver has still open too.</summary>
    public void Compare()
    {
        Compare(IFileSystemDriver.RootNode, IFileSystemDriver.RootNode, "");
        foreach (var opened in _opened)
        {
            if (!opened.IsDirectory)
                CompareFile(opened.Model, opened.Fat, "an open file");
        }
    }

    public void CloseAll()
    {
        while (_opened.Count != 0)
            Close(_opened.Count - 1);
    }

    /// <summary>The volume is opened afresh, with nothing in use.</summary>
    public void Reopen(FatVolume volume)
    {
        foreach (var opened in _opened)
            Model.Release(opened.Model);
        _opened.Clear();
        Volume = volume;
    }

    public static byte[] Read(IFileSystemDriver driver, ulong node, ulong length)
    {
        var bytes = new byte[length];
        for (ulong at = 0; at < length;)
        {
            var count = (uint)Math.Min(length - at, 60_000);
            var buffer = PageBuffer.Allocate(15, out _);
            var status = driver.Read(node, at, count, buffer.Detach(), out var filled, out var read);
            Assert.Equal(Status.Ok, status);
            Assert.Equal(count, read);
            var pages = PageBuffer.Open(filled, out _);
            pages.Read(0, bytes.AsSpan((int)at, (int)count));
            pages.Close();
            at += count;
        }

        return bytes;
    }

    public static Status Write(IFileSystemDriver driver, ulong node, ulong offset, ReadOnlySpan<byte> bytes, ulong time, out ulong at)
    {
        var buffer = PageBuffer.Allocate(bytes.Length / PageBuffer.PageBytes + 1, out _);
        buffer.Write(0, bytes);
        var status = driver.Write(node, offset, (uint)bytes.Length, buffer.Detach(), time, out var returned, out at);
        returned.Close();
        return status;
    }

    /// <summary>Every file and directory of a driver: a file's contents, or null for a directory.</summary>
    public static Dictionary<string, byte[]?> Everything(IFileSystemDriver driver)
    {
        var all = new Dictionary<string, byte[]?>();
        Collect(IFileSystemDriver.RootNode, "");
        return all;

        void Collect(ulong directory, string path)
        {
            ulong position = 0;
            Status status;
            while ((status = driver.ReadDirectory(directory, position, out position, out var name, out var isDirectory, out var length, out _)) == Status.Ok)
            {
                Assert.Equal(Status.Ok, driver.Lookup(directory, name, out var node));
                Assert.True(all.TryAdd(path + "/" + name, isDirectory ? null : Read(driver, node, length)), $"{path}/{name} twice");
                if (isDirectory)
                    Collect(node, path + "/" + name);
                Assert.Equal(Status.Ok, driver.Release(node));
            }

            Assert.Equal(Status.NotFound, status);
        }
    }

    private void Create(Random random, Opened directory, bool isDirectory, bool canBeFull)
    {
        var name = Pick(random);
        ulong model = 0, fat = 0;
        if (Same(() => Model.Create(directory.Model, name, isDirectory, Time, out model), () => Volume.Create(directory.Fat, name, isDirectory, Time, out fat), $"create {name}", canBeFull) == Status.Ok)
            Hold(model, fat, random);
    }

    private void Write(Random random, Opened file, bool canBeFull, int mostBytes)
    {
        Model.GetAttributes(file.Model, out _, out var length, out _, out _);
        var bytes = new byte[random.Next(3) == 0 ? random.Next(1, 40) : random.Next(1, mostBytes)];
        _tag = (byte)(_tag % 250 + 1);
        Array.Fill(bytes, _tag);
        var offset = random.Next(3) switch { 0 => IFileSystemDriver.AtEnd, 1 => (ulong)random.Next((int)length + 1), _ => (ulong)random.Next((int)length + mostBytes) };
        ulong model = 0, fat = 0;
        var status = Same(() => Write(Model, file.Model, offset, bytes, Time, out model), () => Write(Volume, file.Fat, offset, bytes, Time, out fat), $"write {bytes.Length} at {offset}", canBeFull);
        if (status == Status.Ok)
            Assert.Equal(model, fat);
    }

    // The driver first: when the volume is full, the model is spared the request.
    private Status Same(Func<Status> model, Func<Status> fat, string what, bool canBeFull)
    {
        var got = fat();
        if (canBeFull && got == Status.NoSpace)
        {
            Refused++;
            return got;
        }

        return Same(model(), got, what);
    }

    private static Status Same(Status model, Status fat, string what)
    {
        Assert.True(model == fat, $"{what}: {fat} instead of {model}");
        return fat;
    }

    private void Compare(ulong model, ulong fat, string path)
    {
        var ours = List(Volume, fat);
        var theirs = List(Model, model);
        Assert.Equal(theirs.Keys.Order(StringComparer.Ordinal), ours.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, entry) in theirs)
        {
            Assert.Equal(entry, ours[name]);
            Assert.Equal(Status.Ok, Model.Lookup(model, name, out var modelNode));
            Assert.Equal(Status.Ok, Volume.Lookup(fat, name, out var fatNode));
            if (entry.IsDirectory)
                Compare(modelNode, fatNode, path + "/" + name);
            else
                CompareFile(modelNode, fatNode, path + "/" + name);
            Model.Release(modelNode);
            Assert.Equal(Status.Ok, Volume.Release(fatNode));
        }
    }

    private void CompareFile(ulong model, ulong fat, string path)
    {
        Model.GetAttributes(model, out _, out var length, out _, out var modified);
        Assert.Equal(Status.Ok, Volume.GetAttributes(fat, out _, out var fatLength, out _, out var fatModified));
        Assert.True(length == fatLength && modified == fatModified, $"{path}: {fatLength} bytes instead of {length}, changed at {fatModified} instead of {modified}");
        Assert.True(Read(Model, model, length).AsSpan().SequenceEqual(Read(Volume, fat, length)), $"{path} has something else in it");
    }

    private static Dictionary<string, (bool IsDirectory, ulong Length)> List(IFileSystemDriver driver, ulong directory)
    {
        var entries = new Dictionary<string, (bool, ulong)>();
        for (ulong at = 0; driver.ReadDirectory(directory, at, out at, out var name, out var isDirectory, out var length, out _) == Status.Ok;)
            Assert.True(entries.TryAdd(name, (isDirectory, length)), name + " is listed twice");
        return entries;
    }

    private void Hold(ulong model, ulong fat, Random random)
    {
        Model.GetAttributes(model, out var isDirectory, out _, out _, out _);
        _opened.Add(new Opened(model, fat, isDirectory));
        if (_opened.Count > 12)
            Close(random.Next(_opened.Count));
    }

    private void Close(int index)
    {
        Assert.Equal(Status.Ok, Model.Release(_opened[index].Model));
        Assert.Equal(Status.Ok, Volume.Release(_opened[index].Fat));
        _opened.RemoveAt(index);
    }

    private static string Pick(Random random) => Names[random.Next(Names.Length)];

    private Opened Pick(Random random, bool isDirectory)
    {
        Opened[] those = [.. _opened.Where(each => each.IsDirectory == isDirectory)];
        return isDirectory && random.Next(those.Length + 1) == 0 ? new Opened(IFileSystemDriver.RootNode, IFileSystemDriver.RootNode, true)
            : those.Length == 0 ? null! : those[random.Next(those.Length)];
    }

    private sealed record Opened(ulong Model, ulong Fat, bool IsDirectory);
}
