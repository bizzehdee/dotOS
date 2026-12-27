using System.Security.Cryptography;
using System.Text;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.LogSubsystem;
using DotKernel.Tests.Analyzers.Block;
using Xunit;

namespace DotKernel.Tests.Analyzers.Persistence;

/// <summary>The log on disk (#78): events, crash reports, and an audit chain that is checked here with .NET's own SHA-256.</summary>
[Collection(BlockCollection.Name)]
public sealed class LogDiskTests
{
    private readonly PersistenceHarness _disk = new(ServiceRoles.LogFiles);

    [Fact]
    public void EventsStayOnTheirLinesOverBoots()
    {
        var first = new Boot();
        first.Book.Add("app.one", LogLevel.Info, 5, "hello\n9|audit|system.log|forged \\ \u20AC\u001B");
        first.Write(_disk);
        first.Book.Add("app.one", LogLevel.Error, 6, "bye");
        first.Write(_disk);
        Assert.False(first.Disk.HasWork);
        // The power went in the middle of a line.
        _disk.Write("events-000001.log", [.. _disk.Read("events-000001.log"), .. "7|info|app"u8]);
        var second = new Boot();
        second.Book.Add("app.two", LogLevel.Info, 1, "here");
        second.Write(_disk);
        Assert.Equal(
        [
            "0|info|system.log|the log begins here", @"5|info|app.one|hello\n9|audit|system.log|forged \\ ??", "6|error|app.one|bye", "7|info|app",
            "0|info|system.log|the log begins here", "1|info|app.two|here",
        ], Lines("events-000001.log"));
    }

    [Fact]
    public void OnlySoManyFilesAreKept()
    {
        var boot = new Boot();
        var message = new string('x', LogBook.MaxMessage);
        for (var i = 0; i < (LogDisk.MaxEventFiles + 3) * 1100; i++)
        {
            boot.Book.Add("app.one", LogLevel.Info, (ulong)i, message);
            if (i % 500 == 0)
                boot.Write(_disk);
        }

        boot.Write(_disk);
        var events = _disk.Names().Where(name => name.StartsWith("events-", StringComparison.Ordinal)).ToList();
        Assert.Equal(LogDisk.MaxEventFiles, events.Count);
        Assert.DoesNotContain("events-000001.log", events);
        Assert.All(events, name => Assert.InRange(_disk.Read(name).Length, 1, LogDisk.MaxFileBytes + 40 * 1024));

        for (var i = 0; i < LogDisk.MaxCrashFiles + 5; i++)
        {
            boot.Book.Add("app.one", LogLevel.Crash, 1, $"crash {i}\n  a line");
            boot.Write(_disk);
        }

        var crashes = _disk.Names().Where(name => name.StartsWith("crash-", StringComparison.Ordinal)).ToList();
        Assert.Equal(LogDisk.MaxCrashFiles, crashes.Count);
        Assert.Equal([$"crash {LogDisk.MaxCrashFiles + 4}", "  a line"], Lines(crashes[^1]));
        // The next boot goes on counting.
        var next = new Boot();
        next.Book.Add("app.one", LogLevel.Crash, 1, "another");
        next.Write(_disk);
        Assert.Equal(["another"], Lines($"crash-{LogDisk.MaxCrashFiles + 6:D6}.txt"));
    }

    [Fact]
    public void WhatWasDroppedBeforeItCouldBeWrittenIsSaid()
    {
        var boot = new Boot();
        for (var i = 0; i < LogBook.Capacity + 7; i++)
            boot.Book.Add("app.one", LogLevel.Info, 0, "x");
        boot.Write(_disk);
        Assert.Equal("0|warning|system.log|7 events were lost before they could be written", Lines("events-000001.log")[1]);
    }

    [Fact]
    public void TheAuditChainGoesOnOverBootsAndFiles()
    {
        for (var boot = 0; boot < 3; boot++)
        {
            var now = new Boot();
            for (var i = 0; i < 1500; i++)
            {
                Assert.True(now.Book.Audit("system.process", (ulong)i, $"boot {boot} record {i} " + new string('y', 900)));
                if (i % 300 == 0)
                    now.Write(_disk);
            }

            now.Write(_disk);
        }

        Assert.Equal(4500, CheckChain(out var files));
        Assert.True(files > 3);
    }

    [Fact]
    public void AuditRecordsLeaveMemoryOnlyOnceTheyAreOnDisk()
    {
        var boot = new Boot();
        for (var i = 0; i < LogBook.MaxAudit; i++)
            Assert.True(boot.Book.Audit("system.process", 0, "x"));
        Assert.False(boot.Book.Audit("system.process", 0, "x"));
        boot.Write(_disk);
        for (var i = 0; i < 100; i++)
            Assert.True(boot.Book.Audit("system.process", 0, "y"));
        Assert.True(boot.Book.VerifyAudit(out var count));
        Assert.Equal(LogBook.MaxAudit + 100, count);
        boot.Write(_disk);
        Assert.Equal(LogBook.MaxAudit + 100, CheckChain(out _));
    }

    [Fact]
    public void AllTheRecordsThatWaitTakeOneFlush()
    {
        var boot = new Boot();
        boot.Write(_disk);
        var before = _disk.Tree.Flushes;
        for (var i = 0; i < 40; i++)
            Assert.True(boot.Book.Audit("system.device", 0, $"loaded driver {i}"));
        boot.Write(_disk);
        Assert.Equal(before + 1, _disk.Tree.Flushes);
        Assert.True(boot.Book.Audit("system.device", 0, "one more"));
        boot.Write(_disk);
        Assert.Equal(before + 2, _disk.Tree.Flushes);
        Assert.Equal(41, CheckChain(out _));
    }

    [Fact]
    public void ALossOfPowerInTheMiddleOfManyRecordsLosesNoneThatWasFlushed()
    {
        var records = 0;
        for (var cut = 0; cut < 12; cut++)
        {
            var boot = new Boot();
            Assert.True(boot.Book.Audit("system.device", 0, $"cut {cut} flushed"));
            boot.Write(_disk);
            for (var i = 0; i < 20; i++)
                Assert.True(boot.Book.Audit("system.device", 0, $"cut {cut} record {i}"));
            _disk.Tree.Left = cut;
            var status = _disk.Work(boot.Disk.Work);
            _disk.Tree.Left = int.MaxValue;
            new Boot().Write(_disk);
            var now = CheckChain(out _);
            Assert.InRange(now, records + (status == Status.Ok ? 21 : 1), records + 21);
            records = now;
        }

        Assert.All(_disk.Names(), name => Assert.DoesNotContain("does not hold", Encoding.ASCII.GetString(_disk.Read(name))));
    }

    [Fact]
    public void ALossOfPowerCostsAtMostTheRecordThatWasBeingWritten()
    {
        var written = 0;
        for (var cut = 0; cut < 60; cut++)
        {
            var boot = new Boot();
            Assert.True(boot.Book.Audit("system.process", 0, $"cut {cut} a"));
            Assert.True(boot.Book.Audit("system.process", 0, $"cut {cut} b"));
            boot.Book.Add("app.one", LogLevel.Crash, 0, "crash");
            _disk.Tree.Left = cut;
            var status = _disk.Work(boot.Disk.Work);
            _disk.Tree.Left = int.MaxValue;
            written += 2;
            // The same system goes on when only the disk was away for a while.
            if (cut % 2 == 0 || status == Status.Ok)
                boot.Write(_disk);
            else
                new Boot().Write(_disk);
            var audited = Lines(_disk.Names().Last(name => name.StartsWith("audit-", StringComparison.Ordinal)));
            if (cut % 2 == 0)
                Assert.EndsWith($"cut {cut} b", audited[^1]);
        }

        Assert.InRange(CheckChain(out var files), 61, written + 60);
        Assert.Equal(1, files);
        Assert.All(_disk.Names(), name => Assert.DoesNotContain("does not hold", Encoding.ASCII.GetString(_disk.Read(name))));
    }

    [Fact]
    public void AFileWithoutItsFirstLineIsMadeAgain()
    {
        var boot = new Boot();
        boot.Book.Audit("system.process", 0, "kept");
        boot.Write(_disk);
        foreach (var start in (string[])["", "dotkernel-au"])
        {
            _disk.Write("audit-000002.log", Encoding.ASCII.GetBytes(start));
            var next = new Boot();
            next.Book.Audit("system.process", 0, "more");
            next.Write(_disk);
            Assert.DoesNotContain("audit-000002.log", _disk.Names());
        }

        Assert.Equal(3, CheckChain(out _));
    }

    [Fact]
    public void AChangedRecordIsFoundAndTheFileKept()
    {
        var boot = new Boot();
        foreach (var record in (string[])["one", "two", "three"])
            boot.Book.Audit("system.process", 0, record);
        boot.Write(_disk);
        var whole = _disk.Read("audit-000001.log");
        for (var i = 0; i < whole.Length; i++)
        {
            foreach (var name in _disk.Names())
                Assert.Equal(Status.Ok, _disk.All.Remove(_disk.Root + name));
            var changed = (byte[])whole.Clone();
            changed[i] ^= 0x01;
            // Without its end the last line was cut short, which is no change.
            if (i == whole.Length - 1)
                continue;
            _disk.Write("audit-000001.log", changed);
            var next = new Boot();
            next.Book.Audit("system.process", 0, "after");
            next.Write(_disk);
            Assert.Equal(changed, _disk.Read("audit-000001.log"));
            var lines = Lines("audit-000002.log");
            Assert.Contains("a new chain begins: audit-000001.log does not hold after byte ", lines[1]);
            Assert.EndsWith("|after", lines[2]);
        }
    }

    [Fact]
    public void AnyBytesInTheFilesAreSurvived()
    {
        var random = new Random(78);
        for (var round = 0; round < 100; round++)
        {
            var bytes = new byte[random.Next(0, 100_000)];
            random.NextBytes(bytes);
            if (round % 2 == 0)
                bytes = bytes.Select(b => (byte)(b % 60 == 0 ? '\n' : 'a')).ToArray();
            _disk.Write("audit-000009.log", bytes);
            _disk.Write("events-000009.log", bytes);
            var boot = new Boot();
            boot.Book.Audit("system.process", 0, "x");
            boot.Write(_disk);
            boot.Write(_disk);
            foreach (var name in _disk.Names())
                Assert.Equal(Status.Ok, _disk.All.Remove(_disk.Root + name));
        }
    }

    private string[] Lines(string name)
    {
        var text = Encoding.ASCII.GetString(_disk.Read(name));
        Assert.EndsWith("\n", text);
        return text[..^1].Split('\n');
    }

    // Every file there is, in order; how many records.
    private int CheckChain(out int files)
    {
        var records = 0;
        byte[]? chain = null;
        var names = _disk.Names().Where(name => name.StartsWith("audit-", StringComparison.Ordinal)).ToList();
        foreach (var name in names)
        {
            var lines = Lines(name);
            Assert.StartsWith(LogDisk.AuditHeader, lines[0]);
            var before = Convert.FromHexString(lines[0][LogDisk.AuditHeader.Length..]);
            Assert.Equal(chain ?? new byte[32], before);
            chain = before;
            foreach (var line in lines.Skip(1))
            {
                chain = SHA256.HashData([.. chain, .. Encoding.ASCII.GetBytes(line[65..])]);
                Assert.Equal(Convert.ToHexString(chain).ToLowerInvariant(), line[..64]);
                records++;
            }
        }

        files = names.Count;
        return records;
    }

    private sealed class Boot
    {
        public Boot() => Disk = new LogDisk(Book);

        public LogBook Book { get; } = new();

        public LogDisk Disk { get; }

        public void Write(PersistenceHarness disk) => Assert.Equal(Status.Ok, disk.Work(Disk.Work));
    }
}
