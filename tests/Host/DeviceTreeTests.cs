using System.Text;
using DotKernel.Hal.DeviceTree;
using DotKernel.Tests.Host.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed unsafe class DeviceTreeTests
{
    private static readonly string[] QemuExtensions = ["i", "m", "a", "f", "d", "c", "zicsr", "zifencei", "zba"];

    [Fact]
    public void FindsTheCpuNodeOfAHartAndReadsItsProperties()
    {
        var blob = DeviceTreeBuilder.WithCpus((0, ["i", "m"]), (1, QemuExtensions)).Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCpuNode(1, out var node));
        Assert.True(tree.TryGetProperty(node, "riscv,isa-extensions", out var value, out var length));

        var names = Encoding.ASCII.GetString(value, (int)length).TrimEnd('\0').Split('\0');
        Assert.Equal(QemuExtensions, names);
    }

    [Fact]
    public void FindsATopLevelNodeByItsExactName()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("")
            .BeginNode("memory@80000000").EndNode()
            .BeginNode("soc").BeginNode("chosen").Cell("nested", 1).EndNode().EndNode()
            .BeginNode("chosen").Property("rng-seed", [1, 2, 3, 4]).EndNode()
            .EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindTopLevelNode("chosen", out var chosen));
        Assert.True(tree.TryGetProperty(chosen, "rng-seed", out var value, out var length));
        Assert.Equal(4u, length);
        Assert.Equal(3, value[2]);
        Assert.False(tree.TryFindTopLevelNode("memory", out _));
        Assert.False(tree.TryFindTopLevelNode("cpus", out _));
    }

    [Fact]
    public void AHartWithoutACpuNodeIsNotFound()
    {
        var blob = DeviceTreeBuilder.WithCpus((0, QemuExtensions)).Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.False(tree.TryFindCpuNode(5, out _));
    }

    [Fact]
    public void ReadsATwoCellRegAndIgnoresCpuNodesOutsideCpus()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("")
                .BeginNode("soc").BeginNode("cpu@7").Cell("reg", 7).EndNode().EndNode()
                .BeginNode("cpus")
                    .BeginNode("cpu@7").Property("reg", [0, 0, 0, 0, 0, 0, 0, 7]).Strings("status", "okay").EndNode()
                .EndNode()
            .EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCpuNode(7, out var node));
        Assert.True(tree.TryGetProperty(node, "status", out _, out _));
    }

    [Fact]
    public void PropertiesAfterASubnodeAreNotTheNodes()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("").BeginNode("cpus")
                .BeginNode("cpu@0").Cell("reg", 0).BeginNode("child").Cell("inner", 1).EndNode().EndNode()
            .EndNode().EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCpuNode(0, out var node));
        Assert.False(tree.TryGetProperty(node, "inner", out _, out _));
    }

    public static TheoryData<string> MalformedHeaders => ["magic", "total size beyond the buffer", "version too old", "compatible version too new", "structure block outside", "strings block outside"];

    [Theory]
    [MemberData(nameof(MalformedHeaders))]
    public void RejectsAMalformedHeader(string fault)
    {
        var builder = DeviceTreeBuilder.WithCpus((0, QemuExtensions));
        switch (fault)
        {
            case "magic": builder.Magic = 0xD00DFEEE; break;
            case "total size beyond the buffer": builder.TotalSizeAdjustment = 4; break;
            case "version too old": builder.Version = 16; break;
            case "compatible version too new": builder.LastCompatibleVersion = 18; break;
            case "structure block outside": builder.StructOffsetOverride = 0xFFFF_FFF0; break;
            case "strings block outside": builder.StringsSizeOverride = 0x1000; break;
        }

        var blob = builder.Build();
        using var buffer = Load(blob);
        Assert.False(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out _));
    }

    [Fact]
    public void RejectsABlobLargerThanTheSpaceGiven()
    {
        var blob = DeviceTreeBuilder.WithCpus((0, QemuExtensions)).Build();

        using var buffer = Load(blob);
        Assert.False(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length - 1, out _));
        Assert.False(FlattenedDeviceTree.TryOpen(null, (ulong)blob.Length, out _));
    }

    [Fact]
    public void APropertyRunningPastTheStructureBlockEndsTheWalk()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("").BeginNode("cpus")
                .BeginNode("cpu@0").Property("reg", [0, 0, 0, 0], lengthOverride: 0x7FFF_FFFF).EndNode()
            .EndNode().EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.False(tree.TryFindCpuNode(0, out _));
    }

    [Fact]
    public void APropertyNameOutsideTheStringsBlockIsNotRead()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("").BeginNode("cpus")
                .BeginNode("cpu@0").Property("reg", [0, 0, 0, 0], nameOffsetOverride: 1000).EndNode()
            .EndNode().EndNode()
            .Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.False(tree.TryFindCpuNode(0, out _));
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(31, false)]
    public void NodesNestedBeyondTheDepthLimitEndTheWalk(int extraDepth, bool found)
    {
        // The root (depth 1), extraDepth nested nodes, and a leaf inside them at depth extraDepth + 2,
        // then back out and into /cpus. The limit is 32.
        var builder = new DeviceTreeBuilder().BeginNode("");
        for (var i = 0; i < extraDepth; i++)
            builder.BeginNode("n");
        builder.BeginNode("leaf").EndNode();
        for (var i = 0; i < extraDepth; i++)
            builder.EndNode();
        builder.BeginNode("cpus").BeginNode("cpu@0").Cell("reg", 0).EndNode().EndNode().EndNode();
        var blob = builder.Build();

        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.Equal(found, tree.TryFindCpuNode(0, out _));
    }

    private static NativeBuffer Load(byte[] blob)
    {
        var buffer = new NativeBuffer(blob.Length);
        buffer.Write(blob);
        return buffer;
    }
}
