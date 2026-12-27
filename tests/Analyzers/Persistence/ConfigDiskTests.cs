using DotKernel.Abi;
using DotKernel.ConfigSubsystem;
using DotKernel.Interfaces;
using DotKernel.Subsystems;
using DotKernel.Tests.Analyzers.Block;
using Xunit;

namespace DotKernel.Tests.Analyzers.Persistence;

/// <summary>Settings on disk (#78): what stays, whatever is cut short or damaged.</summary>
[Collection(BlockCollection.Name)]
public sealed class ConfigDiskTests
{
    private const string Schema = "config.greeting = string hello\nconfig.count = int 1\n";
    private readonly PersistenceHarness _disk = new(ServiceRoles.ConfigFiles);

    [Fact]
    public void WhatWasSetIsThereAfterAReboot()
    {
        var first = new Boot(Schema);
        first.Set("greeting", @"good \ day = x");
        Assert.Equal(Status.Ok, _disk.Work(first.Disk.Work));
        Assert.False(first.Disk.HasWork);
        Assert.Equal(["app.one.a"], _disk.Names());

        var second = new Boot(Schema);
        Assert.Equal("hello", second.Get("greeting"));
        Assert.Equal(Status.Ok, _disk.Work(second.Disk.Work));
        Assert.Equal((@"good \ day = x", "1"), (second.Get("greeting"), second.Get("count")));
        Assert.Equal(["app.one"], second.Told);
        second.Set("greeting", "again");
        Assert.Equal(Status.Ok, _disk.Work(second.Disk.Work));
        Assert.Equal(["app.one.a", "app.one.b"], _disk.Names());
        Assert.Equal("again", After(Schema).Get("greeting"));
    }

    [Fact]
    public void WhatWasSetBeforeTheDiskCameWins()
    {
        var first = new Boot(Schema);
        first.Set("greeting", "old");
        first.Set("count", "5");
        _disk.Work(first.Disk.Work);
        var second = new Boot(Schema);
        second.Set("greeting", "new");
        Assert.Equal(Status.Ok, _disk.Work(second.Disk.Work));
        Assert.Equal(("new", "5"), (second.Get("greeting"), second.Get("count")));
        var third = After(Schema);
        Assert.Equal(("new", "5"), (third.Get("greeting"), third.Get("count")));
    }

    [Fact]
    public void AnotherVersionsSettingsAreKept()
    {
        var first = new Boot(Schema);
        first.Set("greeting", "mine");
        first.Set("count", "5");
        _disk.Work(first.Disk.Work);

        // This one has no greeting, another type for the count, and something new.
        var other = After("config.count = bool true\nconfig.size = int 3\n");
        Assert.Equal("true", other.Get("count"));
        other.Set("size", "4");
        Assert.Equal(Status.Ok, _disk.Work(other.Disk.Work));
        var back = After(Schema);
        Assert.Equal(("mine", "5"), (back.Get("greeting"), back.Get("count")));
        other.Set("count", "false");
        Assert.Equal(Status.Ok, _disk.Work(other.Disk.Work));
        Assert.Equal("1", After(Schema).Get("count"));
    }

    [Fact]
    public void AnUpdateWhileTheSystemRunsBringsItsOwnSettings()
    {
        var boot = new Boot(Schema);
        boot.Set("greeting", "mine");
        boot.Set("count", "5");
        boot.Declare("config.greeting = string hi\nconfig.count = bool true\nconfig.size = int 3\n");
        Assert.Equal(("mine", "true", "3"), (boot.Get("greeting"), boot.Get("count"), boot.Get("size")));
        Assert.Equal(Status.Ok, _disk.Work(boot.Disk.Work));
        // A schema without a setting is somebody who only looks the section up.
        boot.Declare("");
        Assert.Equal("3", boot.Get("size"));
        // Back again, as after a rollback: what did not fit the other version is still there.
        boot.Declare(Schema);
        Assert.Equal(("mine", "5"), (boot.Get("greeting"), boot.Get("count")));
        Assert.Equal("5", After(Schema).Get("count"));
    }

    [Fact]
    public void ALossOfPowerLeavesTheOldOrTheNewValue()
    {
        var expected = "hello";
        for (var round = 0; round < 6; round++)
        {
            for (var cut = 0; ; cut++)
            {
                var boot = After(Schema);
                Assert.Equal(expected, boot.Get("greeting"));
                var value = $"round {round} cut {cut}";
                boot.Set("greeting", value);
                _disk.Tree.Left = cut;
                var status = _disk.Work(boot.Disk.Work);
                _disk.Tree.Left = int.MaxValue;
                Assert.Equal(status != Status.Ok, boot.Disk.HasWork);
                var now = After(Schema).Get("greeting");
                Assert.True(now == value || (status != Status.Ok && now == expected), $"{now} after {status}");
                expected = now;
                if (status == Status.Ok)
                    break;
                Assert.True(cut < 20);
            }
        }
    }

    [Fact]
    public void AnyDamageToOneCopyLeavesTheOther()
    {
        var boot = new Boot(Schema);
        foreach (var value in (string[])["one", "two"])
        {
            boot.Set("greeting", value);
            Assert.Equal(Status.Ok, _disk.Work(boot.Disk.Work));
        }

        var newest = _disk.Read("app.one.b");
        for (var i = 0; i < newest.Length; i++)
        {
            var damaged = (byte[])newest.Clone();
            damaged[i] ^= 0x10;
            _disk.Write("app.one.b", damaged);
            Assert.Equal("one", After(Schema).Get("greeting"));
            _disk.Write("app.one.b", newest[..i]);
            Assert.Equal("one", After(Schema).Get("greeting"));
        }

        _disk.Write("app.one.b", newest);
        Assert.Equal("two", After(Schema).Get("greeting"));
        _disk.Write("app.one.b", [.. newest, 0]);
        Assert.Equal("one", After(Schema).Get("greeting"));

        // Both: the defaults, and it can be set again.
        _disk.Write("app.one.a", [1, 2, 3]);
        var last = After(Schema);
        Assert.Equal("hello", last.Get("greeting"));
        last.Set("greeting", "three");
        Assert.Equal(Status.Ok, _disk.Work(last.Disk.Work));
        Assert.Equal("three", After(Schema).Get("greeting"));
    }

    [Fact]
    public void WhatIsWrongInAWholeFileIsLeftOut()
    {
        var copies = new TwoCopies("app.one");
        Assert.Equal(Status.Ok, _disk.Work(directory => copies.Load(directory, out _, out _)));
        var text = new ByteText().Add("section app.one").EndLine().Add("count = many").EndLine().Add("Bad Key = 1").EndLine().Add("no value").EndLine()
            .Add("greeting = fine").EndLine().Add(" = ").EndLine();
        Assert.Equal(Status.Ok, _disk.Work(directory => copies.Save(directory, text.Bytes)));
        var boot = After(Schema);
        Assert.Equal(("fine", "1"), (boot.Get("greeting"), boot.Get("count")));

        // One of another section says nothing here.
        Assert.Equal(Status.Ok, _disk.Work(directory => copies.Save(directory, new ByteText().Add("section app.two").EndLine().Add("greeting = other").EndLine().Bytes)));
        Assert.Equal("hello", After(Schema).Get("greeting"));
        Assert.Equal(Status.InvalidArgument, _disk.Work(directory => copies.Save(directory, new byte[TwoCopies.MaxContent + 1])));
    }

    [Theory]
    [InlineData("app.one", true)]
    [InlineData("app.One", false)]
    [InlineData("app.o~1", false)]
    [InlineData("app./x", false)]
    public void OnlyANameThatMeansNoOtherHasAFile(string name, bool can) => Assert.Equal(can, ConfigDisk.CanKeep(name));

    private Boot After(string schema)
    {
        var boot = new Boot(schema);
        Assert.Equal(Status.Ok, _disk.Work(boot.Disk.Work));
        return boot;
    }

    private sealed class Boot
    {
        private readonly ConfigStore _store = new();
        private readonly Section _section;

        public Boot(string schema)
        {
            Disk = new ConfigDisk(_store, section => Told.Add(section.Name));
            _section = _store.Get(_store.Mint(LogBadges.AppDelegator, "app.one", schema, out _))!;
        }

        public ConfigDisk Disk { get; }

        public void Declare(string schema) => Assert.Same(_section, _store.Get(_store.Mint(LogBadges.AppDelegator, "app.one", schema, out _)));

        public List<string> Told { get; } = [];

        public string Get(string key) => _section.Find(key)!.Value;

        public void Set(string key, string value) => Assert.True(ConfigStore.TrySet(_section, key, value, out var error), error);
    }
}
