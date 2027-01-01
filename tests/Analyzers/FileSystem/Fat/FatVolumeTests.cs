using System.Text;
using System.Text.RegularExpressions;
using DotOS.Abi;
using DotOS.Drivers.Fs.Fat32;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Analyzers.FileSystem.Fat;

/// <summary>The FAT32 driver (#76), on volumes that dosfstools makes and checks and mtools fills and empties.</summary>
[Collection(BlockCollection.Name)]
public sealed partial class FatVolumeTests : IDisposable
{
    private const ulong Root = IFileSystemDriver.RootNode;
    private const ulong Time = 1_700_000_000_000_000_000;

    private readonly FatTools _tools = new();
    private readonly List<string> _reports = [];

    public void Dispose() => _tools.Dispose();

    [Theory]
    [InlineData(512, 1, 512, 1)]
    [InlineData(512, 1, 512, 2)]
    [InlineData(512, 8, 512, 3)]
    [InlineData(512, 64, 512, 4)]
    [InlineData(1024, 2, 512, 5)]
    [InlineData(4096, 1, 512, 6)]
    [InlineData(4096, 1, 4096, 7)]
    [InlineData(2048, 4, 2048, 8)]
    public async Task RandomRequestsDoWhatTheModelDoes(int sectorBytes, int perCluster, uint blockBytes, int seed)
    {
        using var model = new ModelVolume(await _tools.FormatAsync(32768, "-S", $"{sectorBytes}", "-s", $"{perCluster}"), blockBytes);
        var pair = new Pair(Open(model));
        var random = new Random(seed);
        var buffers = PageBuffer.Live;
        for (var i = 0; i < 6000; i++)
        {
            pair.Step(random);
            if (i % 50 == 0)
                Assert.Equal(Status.Ok, pair.Volume.WriteBack());
            if (i % 500 == 0)
                pair.Compare();
        }

        Assert.NotEqual(0, pair.Exchanged);
        pair.Compare();
        Assert.Equal(Status.Ok, pair.Volume.Finish());
        await IsCleanAsync(model);
        pair.Reopen(Open(model));
        pair.Compare();
        await SameForMtoolsAsync(model.Bytes, Pair.Everything(pair.Volume));
        Assert.Empty(_reports);
        Assert.InRange(PageBuffer.Live, buffers, buffers + 2);     // each session to the volume keeps one
    }

    [Fact]
    public async Task ItReadsWhatLinuxsToolsWrote()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tools.Folder, "tree")).FullName;
        var random = new Random(5);
        var files = new Dictionary<string, byte[]?>();
        foreach (var name in new[] { "README.TXT", "lower.txt", "A Long Name, with everything+[in] it.html", "\u00fcml\u00e4ut.dat", "sub/deep/deeper/file.bin", "sub/other", "empty" })
        {
            var bytes = new byte[name == "empty" ? 0 : random.Next(1, 90_000)];
            random.NextBytes(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
            await File.WriteAllBytesAsync(Path.Combine(folder, name), bytes, TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(Path.Combine(folder, name), DateTime.UnixEpoch.AddSeconds(1_600_000_000));
            files["/" + name] = bytes;
            for (var parent = Path.GetDirectoryName("/" + name)!; parent.Length > 1; parent = Path.GetDirectoryName(parent)!)
                files[parent] = null;
        }

        for (var i = 0; i < 300; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "sub", $"one of many files, number {i}"), $"{i}", TestContext.Current.CancellationToken);
            files[$"/sub/one of many files, number {i}"] = Encoding.ASCII.GetBytes($"{i}");
        }

        var image = await _tools.FormatAsync(8192);
        foreach (var entry in Directory.GetFileSystemEntries(folder))
            image = await _tools.PutAsync(image, entry);
        var before = image.ToArray();
        var volume = Open(new ModelVolume(image));
        var found = Pair.Everything(volume);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, bytes) in files)
            Assert.Equal(bytes, found[path]);
        Assert.Equal(Status.Ok, volume.Lookup(Root, "readme.txt", out var node));
        Assert.Equal(Status.Ok, volume.Describe(out var format, out var label, out var total, out var free, out _, out var isReadOnly));
        Assert.Equal(("fat32", "TESTS", false), (format, label, isReadOnly));
        Assert.True(free < total && free > total / 2, $"{free} of {total}");
        Assert.Equal(Status.Ok, volume.Release(node));
        Assert.Equal(Status.Ok, volume.Finish());
        Assert.True(before.AsSpan().SequenceEqual(image), "reading changed the volume");
    }

    /// <summary>
    /// Requests, a loss of power, and what is left: what was flushed is there, nothing is broken, and no byte is another file's. A byte
    /// names the file it was written to.
    /// </summary>
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(4, 3)]
    [InlineData(4, 4)]
    [InlineData(16, 5)]
    public async Task ALossOfPowerLosesOnlyWhatWasNotFlushed(int perCluster, int seed)
    {
        var random = new Random(seed);
        var empty = await _tools.FormatAsync(2048, "-s", $"{perCluster}");
        for (var round = 0; round < 40; round++)
        {
            using var model = new ModelVolume([.. empty], isRecording: true);
            var volume = Open(model);
            var files = new List<(string Name, byte Tag, int Length)>();
            byte lastTag = 0;
            var kept = new Dictionary<string, byte[]?>();
            var time = Time;
            Assert.Equal(Status.Ok, volume.Create(Root, "sub", true, Time, out var sub));
            var flushAt = random.Next(120);
            var end = flushAt + random.Next(1, 60);
            for (var i = 0; i < end; i++)
            {
                time += 2_000_000_000;
                if (i == flushAt)
                {
                    Assert.Equal(Status.Ok, volume.Flush());
                    kept = Pair.Everything(volume);
                }

                // Only what comes after the flush, and only new files: what was flushed stays as it was.
                var old = kept.Count == 0 ? 0 : files.FindIndex(file => !kept.ContainsKey("/" + file.Name) && !kept.ContainsKey("/sub/" + file.Name));
                old = old < 0 ? files.Count : old;
                var index = old < files.Count ? random.Next(old, files.Count) : -1;
                var what = random.Next(6);
                if (index < 0 || what < 2)
                {
                    files.Add(($"file {++lastTag} with a long name", lastTag, 0));
                    var into = random.Next(2) == 0 ? Root : sub;
                    Assert.Equal(Status.Ok, volume.Create(into, files[^1].Name, false, time, out var made));
                    Fill(made, lastTag, random.Next(5000), IFileSystemDriver.AtEnd);
                    volume.Release(made);
                    continue;
                }

                var name = files[index].Name;
                var parent = volume.Lookup(Root, name, out var node) == Status.Ok ? Root : sub;
                if (parent == sub)
                    Assert.Equal(Status.Ok, volume.Lookup(sub, name, out node));
                switch (what)
                {
                    case 2:
                        Fill(node, files[index].Tag, random.Next(1, 4000), (ulong)random.Next(9000));
                        break;
                    case 3:
                        Assert.Equal(Status.Ok, volume.SetLength(node, (ulong)random.Next(9000), time));
                        break;
                    case 4:
                        Assert.Equal(Status.Ok, volume.Remove(parent, name));
                        files.RemoveAt(index);
                        break;
                    default:
                        Assert.Equal(Status.Ok, volume.Rename(parent, name, parent == Root ? sub : Root, name));
                        break;
                }

                Assert.Equal(Status.Ok, volume.Release(node));
                if (random.Next(10) == 0)
                    Assert.Equal(Status.Ok, volume.WriteBack());

                void Fill(ulong into, byte tag, int count, ulong at)
                {
                    var bytes = new byte[count];
                    Array.Fill(bytes, tag);
                    if (count != 0)
                        Assert.Equal(Status.Ok, Pair.Write(volume, into, at, bytes, time, out _));
                }
            }

            if (random.Next(2) == 0)
                Assert.Equal(Status.Ok, volume.WriteBack());
            for (var cut = 0; cut < 3; cut++)
            {
                var left = model.AfterPowerCut(random);
                await MayBeLeftAsync(left);
                var reports = _reports.Count;
                using var cutOff = new ModelVolume(left);
                var again = Open(cutOff);
                var found = Pair.Everything(again);
                foreach (var (path, bytes) in kept)
                    Assert.True(found.TryGetValue(path, out var now) && (bytes == null ? now == null : bytes.AsSpan().SequenceEqual(now)), $"round {round}: {path} was flushed, and is not what it was");
                foreach (var (path, bytes) in found)
                {
                    if (bytes == null)
                        continue;
                    var tag = byte.Parse(FileNumber().Match(path).Groups[1].Value);
                    Assert.True(bytes.All(b => b == 0 || b == tag), $"round {round}: {path} has something of another file in it");
                }

                Assert.DoesNotContain(_reports[reports..], line => line.Contains("damaged"));
            }

            _reports.Clear();
        }
    }

    /// <summary>A flushed file is moved, or cut off and made longer again, and the power fails at any moment of writing that down.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFlushedFileOutlivesWhatIsDoneToIt(bool isMoved)
    {
        var random = new Random(1);
        var empty = await _tools.FormatAsync(1024, "-s", "1");
        for (var round = 0; round < 8; round++)
        {
            using var model = new ModelVolume([.. empty], isRecording: true);
            var volume = Open(model);
            Assert.Equal(Status.Ok, volume.Create(Root, "sub", true, Time, out var sub));
            Assert.Equal(Status.Ok, volume.Create(Root, "file 1 with a long name", false, Time, out var node));
            Assert.Equal(Status.Ok, Pair.Write(volume, node, 0, Enumerable.Repeat((byte)1, 4096).ToArray(), Time, out _));
            Assert.Equal(Status.Ok, volume.Flush());
            if (isMoved)
            {
                Assert.Equal(Status.Ok, volume.Rename(Root, "file 1 with a long name", sub, "file 1 with a long name"));
            }
            else
            {
                Assert.Equal(Status.Ok, volume.SetLength(node, 1000, Time));
                Assert.Equal(Status.Ok, Pair.Write(volume, node, 1000, Enumerable.Repeat((byte)1, 2500).ToArray(), Time, out _));
            }

            Assert.Equal(Status.Ok, volume.WriteBack());
            for (var cut = 0; cut < 25; cut++)
            {
                var left = model.AfterPowerCut(random);
                await MayBeLeftAsync(left);
                using var after = new ModelVolume(left);
                var found = Pair.Everything(Open(after)).Values.Where(bytes => bytes != null).ToArray();
                Assert.NotEmpty(found);
                Assert.All(found, bytes => Assert.True(bytes!.Length is 4096 or 1000 or 3500 && bytes.All(b => b == 1), $"{bytes!.Length} bytes"));
                Assert.DoesNotContain(_reports, line => line.Contains("damaged"));
            }
        }
    }

    /// <summary>#166: after each loss of power both directories are there, as they were or the other way round, with all that is in them.</summary>
    [Fact]
    public async Task DirectoriesChangePlacesInOneWrite()
    {
        var random = new Random(1);
        var seen = new HashSet<string>();
        using var model = new ModelVolume(await _tools.FormatAsync(1024, "-s", "1"), isRecording: true);
        var volume = Open(model);
        foreach (var (name, content) in new[] { ("BOOT", (byte)1), ("PREVIOUS", (byte)2) })
        {
            Assert.Equal(Status.Ok, volume.Create(Root, name, true, Time, out var directory));
            Assert.Equal(Status.Ok, volume.Create(directory, "a file with a long name", false, Time, out var node));
            Assert.Equal(Status.Ok, Pair.Write(volume, node, 0, Enumerable.Repeat(content, 3000).ToArray(), Time, out _));
        }

        Assert.Equal(Status.Ok, volume.Flush());
        var writes = model.Writes;
        Assert.Equal(Status.Ok, volume.Lookup(Root, "BOOT", out var held));
        Assert.Equal(Status.Ok, volume.Exchange(Root, "BOOT", "previous"));
        Assert.Equal(writes, model.Writes);
        Assert.Equal(Status.Ok, volume.WriteBack());
        // What is held is the directory, not the name.
        Assert.Equal(Status.Ok, volume.Lookup(Root, "PREVIOUS", out var now));
        Assert.Equal(held, now);
        for (var cut = 0; cut < 40; cut++)
        {
            var left = model.AfterPowerCut(random);
            await MayBeLeftAsync(left);
            using var after = new ModelVolume(left);
            var found = Pair.Everything(Open(after));
            var (boot, previous) = (found["/BOOT/a file with a long name"]!, found["/PREVIOUS/a file with a long name"]!);
            Assert.Equal((3000, 3000, 3), (boot.Length, previous.Length, boot[0] + previous[0]));
            Assert.All(boot, each => Assert.Equal(boot[0], each));
            seen.Add($"{boot[0]}");
        }

        Assert.Equal(["1", "2"], seen.Order());

        Assert.Equal(Status.NotFound, volume.Exchange(Root, "BOOT", "nothing"));
        Assert.Equal(Status.Ok, volume.Exchange(Root, "BOOT", "BOOT"));
        Make(volume, "file");
        Assert.Equal(Status.WrongType, volume.Exchange(Root, "BOOT", "file"));
        for (var i = 0; i < 20; i++)
            Make(volume, $"file {i} with a long name");
        Assert.Equal(Status.Ok, volume.Create(Root, "a directory far away", true, Time, out _));
        Assert.Equal(Status.NotImplemented, volume.Exchange(Root, "BOOT", "a directory far away"));
        Assert.Equal(Status.Ok, volume.Finish());
        await IsCleanAsync(model);
    }

    [Fact]
    public async Task AVolumeIsMarkedCleanOnlyWhenItIs()
    {
        var random = new Random(1);
        var empty = await _tools.FormatAsync(1024, "-s", "1");
        var clean = 0;
        for (var fails = 0; fails < 16; fails++)
        {
            using var model = new ModelVolume([.. empty], isRecording: true);
            var volume = Open(model);
            for (var i = 0; i < 20; i++)
                Assert.Equal(Status.Ok, Make(volume, $"file {i} with a long name"));
            // Its clusters are not in the FAT's first sector, which has the mark.
            Assert.Equal(Status.Ok, volume.Lookup(Root, "file 7 with a long name", out var node));
            Assert.Equal(Status.Ok, Pair.Write(volume, node, 0, new byte[120_000], Time, out _));
            Assert.Equal(Status.Ok, volume.Release(node));
            Assert.Equal(Status.Ok, volume.Flush());
            Assert.Equal(Status.Ok, volume.Lookup(Root, "file 3 with a long name", out node));
            Assert.Equal(Status.Ok, Pair.Write(volume, node, 0, new byte[9000], Time, out _));
            Assert.Equal(Status.Ok, volume.Remove(Root, "file 7 with a long name"));
            // All of it is handed on, and the disk fails to say that it has it; or something fails before that.
            model.FailsFlush = fails >= 6;
            model.FailIn = fails < 6 ? 3 * fails : -1;
            volume.Flush();
            for (var cut = 0; cut < 25; cut++)
            {
                var left = model.AfterPowerCut(random);
                var fat = BitConverter.ToUInt16(left, 14) * 512;
                if ((BitConverter.ToUInt32(left, fat + 4) & 0x0800_0000) == 0)
                    continue;
                clean++;
                var said = await _tools.CheckAsync(left);
                Assert.True(said.Where(line => !line.StartsWith("FATs differ", StringComparison.Ordinal) && line != "  Using first FAT." && !line.StartsWith("Leaving", StringComparison.Ordinal)
                    && !line.StartsWith("Dirty bit", StringComparison.Ordinal) && !line.StartsWith(" Automatically", StringComparison.Ordinal)).ToArray() is [], $"{fails}: {string.Join('\n', said)}");
            }
        }

        Assert.True(clean > 20, $"only {clean} were marked clean");
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(8, 2)]
    public async Task AFullVolumeTakesNothingAndGivesItAllBack(int perCluster, int seed)
    {
        using var model = new ModelVolume(await _tools.FormatAsync(1024, "-s", $"{perCluster}"));
        var pair = new Pair(Open(model));
        pair.Volume.Describe(out _, out _, out _, out var free, out _, out _);
        var random = new Random(seed);
        for (var i = 0; i < 4000; i++)
        {
            pair.Step(random, canBeFull: true, mostBytes: 60_000);
            if (i % 200 == 0)
                pair.Compare();
        }

        Assert.True(pair.Refused > 50, $"only {pair.Refused} requests found it full");
        pair.Compare();
        pair.CloseAll();
        Assert.Equal(Status.Ok, pair.Volume.Finish());
        await IsCleanAsync(model);
        RemoveAll(pair.Volume, Root);
        Assert.Equal(Status.Ok, pair.Volume.Finish());
        await IsCleanAsync(model);
        // The root's directory keeps the clusters it grew by.
        pair.Volume.Describe(out _, out _, out _, out var now, out _, out _);
        Assert.InRange(now, free - 64 * 1024, free);
    }

    /// <summary>A request fails somewhere, and the disk works again after a flush: then everything is as the answers said.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AFailureOfTheDiskForgetsNothing(int seed)
    {
        var random = new Random(seed);
        var empty = await _tools.FormatAsync(2048, "-s", "2");
        for (var round = 0; round < 150; round++)
        {
            using var model = new ModelVolume([.. empty]);
            var volume = Open(model);
            var files = new Dictionary<string, byte>();
            for (var i = 0; i < 30; i++)
            {
                if (i == 10)
                    model.FailIn = random.Next(60);
                var name = $"some file of number {i}";
                if (volume.Create(Root, name, false, Time, out var node) != Status.Ok)
                {
                    volume.Flush();
                    continue;
                }

                var bytes = new byte[random.Next(1, 6000)];
                Array.Fill(bytes, (byte)(i + 1));
                var status = Pair.Write(volume, node, 0, bytes, Time, out _);
                files[name] = status == Status.Ok ? (byte)(i + 1) : (byte)0;
                Assert.Equal(Status.Ok, volume.Release(node));
                if (random.Next(4) == 0 && files.Count > 3)
                {
                    var gone = files.Keys.ElementAt(random.Next(files.Count));
                    if (volume.Remove(Root, gone) == Status.Ok)
                        files.Remove(gone);
                }

                if (random.Next(3) == 0 && volume.WriteBack() != Status.Ok)
                    volume.Flush();
            }

            model.FailIn = -1;
            if (volume.Finish() != Status.Ok)
                Assert.Equal(Status.Ok, volume.Finish());
            var lines = await _tools.CheckAsync(model.Bytes);
            Assert.True(lines.Length == 0, $"round {round}: {string.Join('\n', lines)}");
            var found = Pair.Everything(Open(model));
            Assert.Equal(files.Keys.Select(name => "/" + name).Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
            foreach (var (name, tag) in files)
                Assert.True(tag == 0 || found["/" + name] is { Length: > 0 } bytes && bytes.All(b => b == tag), $"round {round}: {name}");
        }

        Assert.Empty(_reports);
    }

    /// <summary>Random bytes where a volume says what is on it: no request may crash, go on for ever, or leave the volume.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task ADamagedVolumeHarmsNobody(int seed)
    {
        var random = new Random(seed);
        using var good = new ModelVolume(await _tools.FormatAsync(1024, "-s", "1"));
        var filled = new Pair(Open(good));
        for (var i = 0; i < 400; i++)
            filled.Step(random, canBeFull: true, mostBytes: 6000);
        filled.Volume.Finish();
        var reserved = BitConverter.ToUInt16(good.Bytes, 14) * 512;
        var data = reserved + 2 * BitConverter.ToInt32(good.Bytes, 36) * 512;
        int opened = 0, damaged = 0;
        for (var round = 0; round < 400; round++)
        {
            byte[] bytes = [.. good.Bytes];
            for (var i = random.Next(1, 12); i > 0; i--)
            {
                // The boot sector, the FAT, or the first clusters, where the directories are.
                var at = random.Next(3) switch { 0 => random.Next(90), 1 => random.Next(reserved, data), _ => random.Next(data, data + 200 * 512) };
                if (random.Next(2) == 0)
                    bytes[at] = (byte)random.Next(256);
                else
                    BitConverter.TryWriteBytes(bytes.AsSpan(at & ~3), random.Next(3) == 0 ? random.Next() : random.Next(0, 2000));
            }

            using var bad = new ModelVolume(bytes);
            var volume = FatVolume.Open(bad.Open(), _ => { }, out var status);
            if (volume == null)
            {
                Assert.NotEqual(Status.Ok, status);
                continue;
            }

            opened++;
            Visit(volume, random);
            volume.Finish();
            volume.Describe(out _, out _, out _, out _, out _, out var isReadOnly);
            damaged += isReadOnly ? 1 : 0;
        }

        Assert.True(opened > 100 && damaged > 20, $"{opened} opened, {damaged} seen to be damaged");
    }

    [Fact]
    public async Task ShortNamesAreUniqueAndLongOnesKeepTheirCase()
    {
        using var model = new ModelVolume(await _tools.FormatAsync(4096));
        var volume = Open(model);
        for (var i = 0; i < 1000; i++)
            Assert.Equal(Status.Ok, Make(volume, $"Similar name {i}.txt"));
        foreach (var name in new[] { "PLAIN.TXT", "Mixed.txt", "two.dots.txt", ".dots", "no extension at all", "\u0416\u0418\u0412", "+.+" })
            Assert.Equal(Status.Ok, Make(volume, name));
        Assert.Equal(Status.AlreadyExists, Make(volume, "plain.txt"));
        Assert.Equal(Status.AlreadyExists, Make(volume, "MIXED.TXT"));
        Assert.Equal(Status.AlreadyExists, Make(volume, "\u0436\u0438\u0432"));
        // A file's short name is a name of its as well.
        Assert.Equal(Status.AlreadyExists, Make(volume, "simila~1.txt"));
        Assert.Equal(Status.Ok, volume.Lookup(Root, "SIMILA~1.TXT", out var one));
        Assert.Equal(Status.Ok, volume.Lookup(Root, "similar NAME 0.txt", out var same));
        Assert.Equal(one, same);
        foreach (var name in new[] { "", ".", "..", "a/b", "a\\b", "a:b", "a*", "a?", "<a>", "a|b", "\"a\"", "ends.", "ends ", "a\nb", new string('x', 256) })
            Assert.Equal(Status.InvalidArgument, Make(volume, name));
        Assert.Equal(Status.Ok, Make(volume, new string('x', 255)));
        Assert.Equal(Status.Ok, volume.Rename(Root, "PLAIN.TXT", Root, "Plain.txt"));
        Assert.Contains("/Plain.txt", Pair.Everything(volume).Keys);
        Assert.Equal(Status.Ok, volume.Finish());
        await IsCleanAsync(model);
        await SameForMtoolsAsync(model.Bytes, Pair.Everything(volume));
    }

    [Fact]
    public async Task ItSaysWhenAVolumeWasNotUnmounted()
    {
        using var model = new ModelVolume(await _tools.FormatAsync(1024));
        var volume = Open(model);
        Assert.Equal(Status.Ok, Make(volume, "a"));
        Assert.Equal(Status.Ok, volume.WriteBack());
        await IsMarkedAsync(model);
        // Another reader now finds it so, counts for itself, and leaves the mark for a checker.
        var second = Open(new ModelVolume([.. model.Bytes]));
        Assert.Single(_reports);
        Assert.Equal(Status.Ok, Make(second, "b"));
        Assert.Equal(Status.Ok, second.Finish());
        Assert.Equal(Status.Ok, volume.Flush());
        await IsCleanAsync(model);

        // An open file that was removed still has its clusters.
        Assert.Equal(Status.Ok, volume.Lookup(Root, "a", out var node));
        Assert.Equal(Status.Ok, Pair.Write(volume, node, 0, new byte[3000], Time, out _));
        Assert.Equal(Status.Ok, volume.Remove(Root, "a"));
        Assert.Equal(Status.Ok, volume.Flush());
        await IsMarkedAsync(model);
        Assert.Equal(3000, Pair.Read(volume, node, 3000).Length);
        Assert.Equal(Status.Ok, volume.Release(node));
        Assert.Equal(Status.Ok, volume.Flush());
        await IsCleanAsync(model);
    }

    [Fact]
    public async Task AVolumeThatCannotBeWrittenIsOnlyRead()
    {
        var bytes = await _tools.FormatAsync(1024);
        var volume = Open(new ModelVolume(bytes));
        Assert.Equal(Status.Ok, Make(volume, "a"));
        volume.Finish();
        volume = Open(new ModelVolume(bytes) { IsReadOnly = true });
        Assert.Equal(Status.MissingRights, Make(volume, "b"));
        Assert.Equal(Status.MissingRights, volume.Remove(Root, "a"));
        Assert.Equal(Status.MissingRights, volume.Rename(Root, "a", Root, "b"));
        Assert.Equal(Status.Ok, volume.Lookup(Root, "a", out var node));
        Assert.Equal(Status.MissingRights, volume.SetLength(node, 5, Time));
        Assert.Equal(Status.MissingRights, Pair.Write(volume, node, 0, new byte[5], Time, out _));
        Assert.Equal(Status.Ok, volume.Finish());
    }

    [Fact]
    public async Task ManySmallWritesCostFewFlushes()
    {
        using var model = new ModelVolume(await _tools.FormatAsync(4096));
        var volume = Open(model);
        for (var i = 0; i < 200; i++)
        {
            Assert.Equal(Status.Ok, volume.Create(Root, $"small file {i}", false, Time, out var node));
            Assert.Equal(Status.Ok, Pair.Write(volume, node, 0, new byte[100], Time, out _));
            Assert.Equal(Status.Ok, volume.Release(node));
        }

        Assert.Equal(0, model.Flushes);
        Assert.InRange(model.Writes, 200, 400);         // one each for what they contain
    }

    [Theory]
    [InlineData("1980-01-01T00:00:00Z", 0x0021, 0x0000)]
    [InlineData("2000-02-29T23:59:58Z", 0x285D, 0xBF7D)]
    [InlineData("2026-12-26T12:34:56Z", 0x5D9A, 0x645C)]
    [InlineData("2107-12-31T23:59:58Z", 0xFF9F, 0xBF7D)]
    public void TimesAreFats(string text, int date, int time)
    {
        var nanoseconds = (ulong)(DateTimeOffset.Parse(text, null).ToUnixTimeSeconds() * 1_000_000_000);
        FatTime.ToFat(nanoseconds, out var gotDate, out var gotTime, out _);
        Assert.Equal(((uint)date, (uint)time), (gotDate, gotTime));
        Assert.Equal(nanoseconds, FatTime.FromFat(gotDate, gotTime));
        FatTime.ToFat(nanoseconds + 1_990_000_000, out gotDate, out gotTime, out var hundredths);
        Assert.Equal(nanoseconds + 1_990_000_000, FatTime.FromFat(gotDate, gotTime, hundredths));
    }

    [Fact]
    public void WhatIsNoTimeIsUnknown()
    {
        FatTime.ToFat(0, out var date, out var time, out _);
        Assert.Equal((0u, 0u), (date, time));
        foreach (var (badDate, badTime) in new[] { (0u, 0u), (0x0020u, 0u), (0x01A1u, 0u), (0x005Eu, 0u), (0x0021u, 0xF800u), (0x0021u, 0x07A0u), (0x0021u, 0x001Eu) })
            Assert.Equal(0ul, FatTime.FromFat(badDate, badTime));
        FatTime.ToFat(ulong.MaxValue, out date, out _, out _);
        Assert.Equal(0xFF9Fu, date);
        FatTime.ToFat(1, out date, out _, out _);
        Assert.Equal(0x0021u, date);
    }

    [GeneratedRegex("file (\\d+) with")]
    private static partial Regex FileNumber();

    private static Status Make(FatVolume volume, string name)
    {
        var status = volume.Create(Root, name, false, Time, out var node);
        if (status == Status.Ok)
            Assert.Equal(Status.Ok, volume.Release(node));
        return status;
    }

    private static void RemoveAll(FatVolume volume, ulong directory)
    {
        while (volume.ReadDirectory(directory, 0, out _, out var name, out var isDirectory, out _, out _) == Status.Ok)
        {
            if (isDirectory)
            {
                Assert.Equal(Status.Ok, volume.Lookup(directory, name, out var node));
                RemoveAll(volume, node);
                volume.Release(node);
            }

            Assert.Equal(Status.Ok, volume.Remove(directory, name));
        }
    }

    // Everything there is, as far as it goes, and some changes.
    private static void Visit(FatVolume volume, Random random)
    {
        var left = 300;
        Go(Root, 0);

        void Go(ulong directory, int depth)
        {
            ulong at = 0;
            while (left-- > 0 && volume.ReadDirectory(directory, at, out at, out var name, out var isDirectory, out var length, out _) == Status.Ok)
            {
                if (volume.Lookup(directory, name, out var node) != Status.Ok)
                    continue;
                if (isDirectory && depth < 8)
                {
                    Go(node, depth + 1);
                }
                else if (!isDirectory)
                {
                    var buffer = PageBuffer.Allocate(2, out _);
                    volume.Read(node, length / 2, 8192, buffer.Detach(), out var filled, out _);
                    filled.Close();
                    if (random.Next(3) == 0)
                        Pair.Write(volume, node, IFileSystemDriver.AtEnd, new byte[2000], Time, out _);
                    if (random.Next(5) == 0)
                        volume.SetLength(node, length / 3, Time);
                }

                if (random.Next(6) == 0)
                    volume.Remove(directory, name);
                if (random.Next(6) == 0)
                    volume.Rename(directory, name, Root, $"moved {left}");
                volume.Release(node);
            }

            if (volume.Create(directory, $"new {left}", random.Next(2) == 0, Time, out var made) == Status.Ok)
                volume.Release(made);
        }
    }

    private FatVolume Open(ModelVolume model)
    {
        var volume = FatVolume.Open(model.Open(), _reports.Add, out var status);
        Assert.Equal(Status.Ok, status);
        return volume!;
    }

    // Nothing worse than what a loss of power may leave.
    private async Task MayBeLeftAsync(byte[] image)
    {
        var said = string.Concat((await _tools.CheckAsync(image)).Select(line => line + "\n"));
        Assert.True(FsckReport.IsHarmless(said), said);
    }

    private async Task IsCleanAsync(ModelVolume model)
    {
        var lines = await _tools.CheckAsync(model.Bytes);
        Assert.True(lines.Length == 0, string.Join('\n', lines));
    }

    private async Task IsMarkedAsync(ModelVolume model)
    {
        var lines = await _tools.CheckAsync(model.Bytes);
        Assert.True(lines.Any(line => line.StartsWith("Dirty bit is set", StringComparison.Ordinal)), string.Join('\n', lines));
    }

    private async Task SameForMtoolsAsync(byte[] image, Dictionary<string, byte[]?> files)
    {
        var folder = await _tools.TakeAsync(image);
        var found = Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).ToDictionary(path => path[folder.Length..]);
        Assert.Equal(files.Keys.Order(StringComparer.Ordinal), found.Keys.Order(StringComparer.Ordinal));
        foreach (var (path, bytes) in files)
        {
            if (bytes != null)
                Assert.Equal(bytes, await File.ReadAllBytesAsync(found[path], TestContext.Current.CancellationToken));
        }
    }
}
