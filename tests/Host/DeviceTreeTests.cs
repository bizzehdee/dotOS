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

    // A cut-down QEMU arm virt tree: root cells 2/2, a GICv3, a PL011, and a bus whose children use 1/1.
    private static byte[] PlatformTree() => new DeviceTreeBuilder()
        .BeginNode("")
        .Cell("#address-cells", 2).Cell("#size-cells", 2)
        .Strings("compatible", "linux,dummy-virt")
        .BeginNode("intc@8000000")
        .Strings("compatible", "arm,gic-v3")
        .Property("reg", Cells(0, 0x0800_0000, 0, 0x10000, 0, 0x080A_0000, 0, 0xF6_0000))
        .EndNode()
        .BeginNode("pl011@9000000")
        .Strings("compatible", "arm,pl011", "arm,primecell")
        .Property("reg", Cells(0, 0x0900_0000, 0, 0x1000))
        .Property("interrupts", Cells(0, 1, 4))
        .EndNode()
        .BeginNode("bus")
        .Cell("#address-cells", 1).Cell("#size-cells", 1)
        .BeginNode("uart@100")
        .Strings("compatible", "ns16550a")
        .Property("reg", Cells(0x100, 0x20))
        .EndNode()
        .EndNode()
        .BeginNode("other")
        .Cell("#address-cells", 2).Cell("#size-cells", 1)
        .BeginNode("dev@1")
        .Strings("compatible", "test,two-one")
        .Property("reg", Cells(1, 0x2000, 0x30))
        .EndNode()
        .EndNode()
        .EndNode()
        .Build();

    [Fact]
    public void ANodeIsFoundByAnyStringInItsCompatibleList()
    {
        var blob = PlatformTree();
        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));

        Assert.True(tree.TryFindCompatible("arm,primecell", out var uart, out var addressCells, out var sizeCells));
        Assert.Equal((2u, 2u), (addressCells, sizeCells));
        Assert.True(tree.TryReadReg(uart, 0, addressCells, sizeCells, out var address, out var size));
        Assert.Equal((0x0900_0000UL, 0x1000UL), (address, size));
        Assert.False(tree.TryFindCompatible("arm,pl0", out _, out _, out _));
        Assert.False(tree.TryFindCompatible("linux,dummy-virt", out _, out _, out _));    // the root is not a device
    }

    [Fact]
    public void RegEntriesAreReadByIndexWithTheParentsCells()
    {
        var blob = PlatformTree();
        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));

        Assert.True(tree.TryFindCompatible("arm,gic-v3", out var gic, out var ac, out var sc));
        Assert.True(tree.TryReadReg(gic, 1, ac, sc, out var redistributors, out var length));
        Assert.Equal((0x080A_0000UL, 0xF6_0000UL), (redistributors, length));
        Assert.False(tree.TryReadReg(gic, 2, ac, sc, out _, out _));

        Assert.True(tree.TryFindCompatible("ns16550a", out var uart, out ac, out sc));
        Assert.Equal((1u, 1u), (ac, sc));
        Assert.True(tree.TryReadReg(uart, 0, ac, sc, out var address, out var size));
        Assert.Equal((0x100UL, 0x20UL), (address, size));

        Assert.True(tree.TryFindCompatible("test,two-one", out var device, out ac, out sc));
        Assert.Equal((2u, 1u), (ac, sc));
        Assert.True(tree.TryReadReg(device, 0, ac, sc, out address, out size));
        Assert.Equal((0x1_0000_2000UL, 0x30UL), (address, size));
    }

    [Fact]
    public void CellsOfAPropertyAreReadByIndex()
    {
        var blob = PlatformTree();
        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCompatible("arm,pl011", out var uart, out _, out _));

        Assert.True(tree.TryReadCell(uart, "interrupts", 1, out var number));
        Assert.Equal(1u, number);
        Assert.False(tree.TryReadCell(uart, "interrupts", 3, out _));
        Assert.False(tree.TryReadCell(uart, "missing", 0, out _));
    }

    [Fact]
    public void ARegShorterThanItsCellsSayIsNotRead()
    {
        var blob = new DeviceTreeBuilder()
            .BeginNode("")
            .BeginNode("dev").Strings("compatible", "test,short").Property("reg", Cells(0, 0x1000)).EndNode()
            .EndNode()
            .Build();
        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCompatible("test,short", out var node, out var ac, out var sc));

        Assert.Equal((2u, 1u), (ac, sc));    // the specification's defaults
        Assert.False(tree.TryReadReg(node, 0, ac, sc, out _, out _));
    }

    [Fact]
    public void TheUsedSizeEndsAtTheLastBlockWhateverTotalSizeClaims()
    {
        var builder = DeviceTreeBuilder.WithCpus((0, QemuExtensions));
        var exact = builder.Build();
        builder.TotalSizeAdjustment = 4096;
        var padded = builder.Build();
        Array.Resize(ref padded, padded.Length + 4096);
        using var buffer = Load(padded);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)padded.Length, out var tree));

        Assert.Equal((uint)exact.Length, tree.UsedSize);
        FlattenedDeviceTree.SetTotalSize(buffer.Pointer, tree.UsedSize);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, tree.UsedSize, out var cut));
        Assert.True(cut.TryFindCpuNode(0, out _));
    }

    // A cut-down QEMU riscv virt tree under aia=aplic-imsic: hart 0's cpu-intc (phandle 2), the S-level
    // APLIC (phandle 6, MSI mode through IMSIC phandle 4), the M-level APLIC, and the UART.
    private static byte[] AiaTree() => new DeviceTreeBuilder()
        .BeginNode("")
        .Cell("#address-cells", 2).Cell("#size-cells", 2)
        .BeginNode("cpus")
        .Cell("#address-cells", 1).Cell("#size-cells", 0).Cell("timebase-frequency", 10_000_000)
        .BeginNode("cpu@0")
        .Cell("phandle", 1).Cell("reg", 0)
        .BeginNode("interrupt-controller").Cell("#interrupt-cells", 1).Strings("compatible", "riscv,cpu-intc").Cell("phandle", 2).EndNode()
        .EndNode()
        .EndNode()
        .BeginNode("soc")
        .Cell("#address-cells", 2).Cell("#size-cells", 2)
        .BeginNode("serial@10000000")
        .Property("interrupts", Cells(10, 4)).Cell("interrupt-parent", 6)
        .Property("reg", Cells(0, 0x1000_0000, 0, 0x100)).Strings("compatible", "ns16550a")
        .EndNode()
        .BeginNode("interrupt-controller@d000000")
        .Cell("phandle", 6).Cell("riscv,num-sources", 0x60).Property("reg", Cells(0, 0x0D00_0000, 0, 0x8000))
        .Cell("msi-parent", 4).Strings("compatible", "qemu,aplic", "riscv,aplic")
        .EndNode()
        .BeginNode("interrupt-controller@c000000")
        .Cell("phandle", 5).Property("riscv,children", Cells(6)).Property("reg", Cells(0, 0x0C00_0000, 0, 0x8000))
        .Cell("msi-parent", 3).Strings("compatible", "qemu,aplic", "riscv,aplic")
        .EndNode()
        .BeginNode("interrupt-controller@28000000")
        .Cell("phandle", 4).Cell("riscv,num-ids", 0xFF).Property("reg", Cells(0, 0x2800_0000, 0, 0x1000))
        .Property("interrupts-extended", Cells(2, 9)).Strings("compatible", "qemu,imsics", "riscv,imsics")
        .EndNode()
        .EndNode()
        .EndNode()
        .Build();

    [Fact]
    public void LaterMatchesOfACompatibleStringAreFoundByIndex()
    {
        var blob = AiaTree();
        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));

        Assert.True(tree.TryFindCompatible("riscv,aplic", 0, out var first, out var ac, out var sc));
        Assert.True(tree.TryFindCompatible("riscv,aplic", 1, out var second, out _, out _));
        Assert.False(tree.TryFindCompatible("riscv,aplic", 2, out _, out _, out _));
        Assert.True(tree.TryReadReg(first, 0, ac, sc, out var firstBase, out _));
        Assert.True(tree.TryReadReg(second, 0, ac, sc, out var secondBase, out _));
        Assert.Equal((0x0D00_0000UL, 0x0C00_0000UL), (firstBase, secondBase));
    }

    [Fact]
    public void ANodeIsFoundByItsPhandle()
    {
        var blob = AiaTree();
        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCompatible("riscv,aplic", out var aplic, out _, out _));
        Assert.True(tree.TryReadCell(aplic, "msi-parent", 0, out var msiParent));

        Assert.True(tree.TryFindByPhandle(msiParent, out var imsic));
        Assert.True(tree.TryReadCell(imsic, "riscv,num-ids", 0, out var ids));
        Assert.Equal(0xFFu, ids);
        Assert.True(tree.TryFindByPhandle(2, out var intc));
        Assert.True(tree.TryReadCell(intc, "#interrupt-cells", 0, out var cells));
        Assert.Equal(1u, cells);
        Assert.False(tree.TryFindByPhandle(99, out _));
    }

    [Fact]
    public void ACpusInterruptControllerIsFoundAsItsChild()
    {
        var blob = AiaTree();
        using var buffer = Load(blob);
        Assert.True(FlattenedDeviceTree.TryOpen(buffer.Pointer, (ulong)blob.Length, out var tree));
        Assert.True(tree.TryFindCpuNode(0, out var cpu));

        Assert.True(tree.TryFindChild(cpu, "interrupt-controller", out var intc));
        Assert.True(tree.TryReadCell(intc, "phandle", 0, out var phandle));
        Assert.Equal(2u, phandle);
        Assert.False(tree.TryFindChild(cpu, "cache", out _));
        Assert.True(tree.TryFindTopLevelNode("soc", out var soc));
        Assert.True(tree.TryFindChild(soc, "serial", out var serial));
        Assert.True(tree.TryReadCell(serial, "interrupt-parent", 0, out var parent));
        Assert.Equal(6u, parent);
        Assert.False(tree.TryFindChild(soc, "interrupt-controller@d00", out _));     // names are compared without their unit
    }

    private static byte[] Cells(params uint[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            bytes[4 * i] = (byte)(values[i] >> 24);
            bytes[4 * i + 1] = (byte)(values[i] >> 16);
            bytes[4 * i + 2] = (byte)(values[i] >> 8);
            bytes[4 * i + 3] = (byte)values[i];
        }

        return bytes;
    }

    private static NativeBuffer Load(byte[] blob)
    {
        var buffer = new NativeBuffer(blob.Length);
        buffer.Write(blob);
        return buffer;
    }
}
