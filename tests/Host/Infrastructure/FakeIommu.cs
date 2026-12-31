using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;
using DotKernel.Hal.RiscV64;
using Xunit;

namespace DotOS.Tests.Host.Infrastructure;

/// <summary>
/// An IOMMU in memory, with Sv48 tables. It is as lazy as a real one may be: what a device could reach stays reachable until a flush, and
/// it goes on reading the tables that were there.
/// </summary>
internal sealed unsafe class FakeIommu(FramePool pool, uint device) : IIommu
{
    private readonly HashSet<ulong> _cached = [];
    private PhysAddr _attached;

    public bool IsAnswering { get; set; } = true;

    public bool CanAttach { get; set; } = true;

    public int Attached { get; private set; }

    /// <summary>Frames in use at the last flush, before anything was given back.</summary>
    public int InUseAtFlush { get; private set; }

    public string Name => "fake";

    public uint LastDomain => 7;

    public bool TranslatesMsis => true;

    public bool OpeningNeedsFlush { get; set; }

    public int Flushes { get; private set; }

    public bool Covers(uint requesterId) => requesterId == device;

    public bool TryCreateTables(in PageTableMemory memory, out PhysAddr root) => PageTableEditor<Sv48PageTableFormat>.TryCreateRoot(memory, out root);

    public MapResult Map(in PageTableMemory memory, PhysAddr root, PhysAddr page, bool isRegisters)
    {
        var result = PageTableEditor<Sv48PageTableFormat>.Map(memory, root, new VirtAddr(page.Value), page, PageFlags.Read | PageFlags.Write, PageSize.Size4K);
        if (result == MapResult.Mapped)
            _cached.Add(page.Value);        // it may look at any time
        return result;
    }

    public void Unmap(in PageTableMemory memory, PhysAddr root, PhysAddr page) =>
        PageTableEditor<Sv48PageTableFormat>.Unmap(memory, root, new VirtAddr(page.Value), PageSize.Size4K);

    public void DestroyTables(in PageTableMemory memory, PhysAddr root)
    {
        Assert.Equal(0UL, _attached.Value);
        PageTableEditor<Sv48PageTableFormat>.DestroyUserHalf(memory, root, 256, &Keep);
        memory.FreeFrame(root.Value);
    }

    public bool TryAttach(uint requesterId, PhysAddr root, uint domain)
    {
        if (!CanAttach)
            return false;
        Attached++;
        _attached = root;
        return true;
    }

    public bool TryRestore() => IsAnswering;

    public void Detach(uint requesterId)
    {
        Attached--;
        _attached = default;
    }

    public bool TryFlush(uint domain)
    {
        InUseAtFlush = pool.InUse;
        Flushes++;
        if (!IsAnswering)
            return false;
        _cached.RemoveWhere(page => !IsInTables(page));
        return true;
    }

    public bool Reaches(ulong page) => Attached == 1 && (_cached.Contains(page) || IsInTables(page));

    public bool TryGetFaultLine(out IrqLine line)
    {
        line = default;
        return false;
    }

    public void ReportFaults()
    {
    }

    public bool TryTakeFault(out IommuFault fault)
    {
        fault = default;
        return false;
    }

    private bool IsInTables(ulong page) =>
        _attached.Value != 0 && PageTableEditor<Sv48PageTableFormat>.Translate(pool.Memory, _attached, new VirtAddr(page), out var at, out _, out _) && at.Value == page;

    private static void Keep(ulong physical, ulong bytes)
    {
    }
}
