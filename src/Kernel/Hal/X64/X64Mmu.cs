using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe class X64Mmu : IHalMmu
    {
        private const uint LeafFeatures = 0x1;
        private const int PatBit = 16;                  // CPUID 1 EDX
        private const uint MsrPat = 0x277;

        // IA32_PAT, entry n in byte n: WB, WT, UC-, UC, WP, WC, UC-, UC. Entries 0-5 are what Limine
        // programs, so no mapping in use changes type; the page-table format relies on 0 (WB), 3 (UC)
        // and 5 (WC). Memory type encodings: Intel SDM Vol. 3A, "Page Attribute Table".
        private const ulong PatLayout = 0x0007_0105_0007_0406;

        private const uint LeafExtendedMax = 0x8000_0000;
        private const uint LeafExtendedFeatures = 0x8000_0001;
        private const int Page1GbBit = 26;              // CPUID 0x80000001 EDX
        private const ulong Cr3AddressMask = 0x000F_FFFF_FFFF_F000;

        // CR3 bit 63 with CR4.PCIDE: keep the new PCID's TLB entries (Intel SDM Vol. 3A, "Mov to CR3").
        private const ulong Cr3NoFlush = 1UL << 63;
        private const int PcidCount = 4096;
        private const ulong PageBytes = 4096;
        private const int TopLevelShift = 39;

        private static PageTableMemory s_memory;
        private static ulong s_kernelRoot;

        // While programs run on page tables without the kernel (#113): a root whose kernel half has only what the CPU needs on its way
        // in and out. Every program's root has the same tables there, so what is added later, for a CPU that starts, is in all of them.
        private static ulong s_entryRoot;
        private static int s_isSharing;

        // CpuLocal.Hal, read by TrapEntry.S.
        private const int KernelCr3Slot = 0;
        private const int ProgramCr3Slot = 1;
        private const int EntryStackSlot = 2;

        private X64Mmu()
        {
        }

        public static string FormatName => "x86-64 4-level";

        public static PhysAddr CurrentRoot => new(Instructions.ReadCr3() & Cr3AddressMask);

        // Limine enables 4-level paging unless asked for 5-level, which the kernel does not ask for.
        // Programs the PAT, and checks it took, before any mapping that relies on it exists.
        public static bool Initialise(PageTableMemory memory)
        {
            s_memory = memory;
            CpuidResult r;
            Instructions.Cpuid(LeafFeatures, 0, &r);
            var pat = (r.Edx & (1u << PatBit)) != 0;
            X64PageTableFormat.PageAttributeTable = pat;
            if (pat)
            {
                Instructions.WriteMsr(MsrPat, PatLayout);
                if (Instructions.ReadMsr(MsrPat) != PatLayout)
                    return false;
            }

            Instructions.Cpuid(LeafExtendedMax, 0, &r);
            var gigabytePages = false;
            if (r.Eax >= LeafExtendedFeatures)
            {
                Instructions.Cpuid(LeafExtendedFeatures, 0, &r);
                gigabytePages = (r.Edx & (1u << Page1GbBit)) != 0;
            }

            X64PageTableFormat.GigabytePages = gigabytePages;
            return true;
        }

        public static bool SupportsPageSize(PageSize size) => size != PageSize.Size1G || X64PageTableFormat.GigabytePages;

        public static bool TryCreateRoot(out PhysAddr root) => PageTableEditor<X64PageTableFormat>.TryCreateRoot(s_memory, out root);

        public static MapResult Map(PhysAddr root, VirtAddr virtualAddress, PhysAddr physical, PageFlags flags, PageSize size)
        {
            var result = PageTableEditor<X64PageTableFormat>.Map(s_memory, root, virtualAddress, physical, flags, size);
            if (result == MapResult.Mapped)
                CopyToProgramRoot(root, virtualAddress);
            return result;
        }

        // A table that this empties is kept until no CPU can go through it (HeldTables), so it may leave the program's root after the
        // kernel's.
        public static UnmapResult Unmap(PhysAddr root, VirtAddr virtualAddress, PageSize size)
        {
            var result = PageTableEditor<X64PageTableFormat>.Unmap(s_memory, root, virtualAddress, size);
            if (result == UnmapResult.Unmapped)
                CopyToProgramRoot(root, virtualAddress);
            return result;
        }

        // The program's root has the same tables for the user half: only its top level is its own (#113).
        private static void CopyToProgramRoot(PhysAddr root, VirtAddr virtualAddress)
        {
            if (!X64Cpu.IsolatesPrograms || virtualAddress.Value >= UserLimit)
                return;
            var index = virtualAddress.Value >> TopLevelShift;
            s_memory.Table(root.Value + X64RootPair.ProgramRootOffset)[index] = s_memory.Table(root.Value)[index];
        }

        public static bool Translate(PhysAddr root, VirtAddr virtualAddress, out PhysAddr physical, out PageFlags flags, out PageSize size) =>
            PageTableEditor<X64PageTableFormat>.Translate(s_memory, root, virtualAddress, out physical, out flags, out size);

        public static void Activate(PhysAddr root) => Instructions.SwitchPageTables(root.Value);

        // INVLPG drops the page for the PCID in use, and for every other one only if it is global, which the kernel's are not while
        // programs are isolated (#113).
        public static void InvalidateLocal(VirtAddr virtualAddress)
        {
            if (X64Cpu.IsolatesPrograms && X64Cpu.PcidEnabled)
                Instructions.InvalidateAllPcids();
            else
                Instructions.InvalidatePage(virtualAddress.Value);
        }

        // The lower half of 4-level paging: bit 47 clear.
        public static ulong UserLimit => 1UL << 47;

        public static int UserRootEntries => 256;

        public static bool PrepareKernelRoot(PhysAddr kernelRoot)
        {
            s_kernelRoot = kernelRoot.Value;
            return PageTableEditor<X64PageTableFormat>.FillKernelHalf(s_memory, kernelRoot) && (!X64Cpu.IsolatesPrograms || TryCreateEntryRoot());
        }

        private static bool TryCreateEntryRoot()
        {
            if (!TryCreateRoot(out var root) || !PageTableEditor<X64PageTableFormat>.FillKernelHalf(s_memory, root))
                return false;
            s_entryRoot = root.Value;
            var tables = Instructions.TrapTables();
            ShareWithPrograms(tables->EntryTextStart, tables->EntryTextEnd - tables->EntryTextStart, PageFlags.Read | PageFlags.Execute);
            ShareWithPrograms((ulong)tables->Idt, PageBytes, PageFlags.Read);
            var firstStack = tables->DoubleFaultStackTop - (tables->NmiStackTop - tables->DoubleFaultStackTop);
            ShareWithPrograms(firstStack, tables->MachineCheckStackTop - firstStack, PageFlags.Read | PageFlags.Write);
            return true;
        }

        /// <summary>
        /// Has the pages of the kernel's at <paramref name="start"/> in every program's page tables too, if those are without the
        /// kernel. Whole pages, which hold nothing else: whatever is in them, a program can find out on a CPU that Meltdown affects.
        /// </summary>
        internal static void ShareWithPrograms(ulong start, ulong bytes, PageFlags flags)
        {
            if (!X64Cpu.IsolatesPrograms)
                return;
            // CPUs start at the same time, with their interrupts masked.
            while (Interlocked.Exchange(ref s_isSharing, 1) != 0)
                Instructions.SpinWaitHint();
            for (var page = start; page < start + bytes; page += PageBytes)
            {
                if (!Translate(new PhysAddr(s_kernelRoot), new VirtAddr(page), out var frame, out _, out _))
                    continue;
                PageTableEditor<X64PageTableFormat>.Map(s_memory, new PhysAddr(s_entryRoot), new VirtAddr(page), frame, flags, PageSize.Size4K);
            }

            Volatile.Write(ref s_isSharing, 0);
        }

        /// <summary>The root that programs run on in the address space of <paramref name="root"/>; false when that is the same one.</summary>
        public static bool TryGetProgramRoot(PhysAddr root, out PhysAddr program)
        {
            program = new PhysAddr(root.Value + X64RootPair.ProgramRootOffset);
            return X64Cpu.IsolatesPrograms;
        }

        /// <summary>Before a CPU uses its block for the first time, or again: what the way in from user mode finds in it (TrapEntry.S).</summary>
        internal static void PrepareEntry(CpuLocal* local)
        {
            if (!X64Cpu.IsolatesPrograms)
                return;
            var index = (int)local->Index;
            ShareWithPrograms((ulong)local, PageBytes, PageFlags.Read | PageFlags.Write);
            ShareWithPrograms((ulong)X64Trap.Block(index), X64Trap.BlockBytes, PageFlags.Read | PageFlags.Write);
            local->Hal[EntryStackSlot] = X64Trap.EntryStackTop(index);
            local->Hal[KernelCr3Slot] = X64RootPair.Kernel(s_kernelRoot, 0, X64Cpu.PcidEnabled);
        }

        public static bool TryCreateUserRoot(PhysAddr kernelRoot, out PhysAddr root)
        {
            if (X64Cpu.IsolatesPrograms)
            {
                root = new PhysAddr(s_memory.AllocateZeroedPair());
                if (root.Value == 0)
                    return false;
                PageTableEditor<X64PageTableFormat>.CopyKernelHalf(s_memory, new PhysAddr(s_entryRoot), new PhysAddr(root.Value + X64RootPair.ProgramRootOffset));
            }
            else if (!PageTableEditor<X64PageTableFormat>.TryCreateRoot(s_memory, out root))
            {
                return false;
            }

            PageTableEditor<X64PageTableFormat>.CopyKernelHalf(s_memory, kernelRoot, root);
            return true;
        }

        public static int UserRootFrames => X64Cpu.IsolatesPrograms ? 2 : 1;

        public static void DestroyUserHalf(PhysAddr root, delegate*<ulong, ulong, void> freeLeaf) =>
            PageTableEditor<X64PageTableFormat>.DestroyUserHalf(s_memory, root, UserRootEntries, freeLeaf);

        public static int AsidCount => !X64Cpu.PcidEnabled ? 1 : X64Cpu.IsolatesPrograms ? X64RootPair.PcidCount : PcidCount;

        // Without PCIDs a CR3 load drops every non-global entry, so the flush request is moot.
        public static void ActivateUser(PhysAddr root, int asid, bool flush)
        {
            if (X64Cpu.IsolatesPrograms)
            {
                var kernel = X64RootPair.Kernel(root.Value, asid, X64Cpu.PcidEnabled);
                var local = Instructions.ReadCpuLocal();
                local->Hal[ProgramCr3Slot] = X64RootPair.Program(root.Value, asid, X64Cpu.PcidEnabled);
                // An NMI from here on loads this one: it exists already.
                Volatile.Write(ref local->Hal[KernelCr3Slot], kernel);
                Instructions.WriteCr3(flush ? X64RootPair.Flushing(kernel) : kernel);
                return;
            }

            if (!X64Cpu.PcidEnabled)
            {
                Instructions.WriteCr3(root.Value);
                return;
            }

            Instructions.WriteCr3(root.Value | (uint)asid | (flush ? 0 : Cr3NoFlush));
        }

        // The kernel's root, PCID 0. Its user half is empty, so no user address can be reached through it.
        public static void ActivateKernelOnly()
        {
            var kernel = s_kernelRoot | (X64Cpu.PcidEnabled ? Cr3NoFlush : 0);
            // Before the last address space may go: an NMI loads what is here.
            if (X64Cpu.IsolatesPrograms)
                Volatile.Write(ref Instructions.ReadCpuLocal()->Hal[KernelCr3Slot], kernel);
            Instructions.WriteCr3(kernel);
        }

        // INVPCID type 1 drops one PCID's non-global entries; without PCIDs, reloading CR3 drops them all.
        public static void InvalidateAsidLocal(int asid)
        {
            if (!X64Cpu.PcidEnabled)
            {
                Instructions.WriteCr3(Instructions.ReadCr3());
                return;
            }

            Instructions.InvalidatePcid((ulong)asid);
            if (X64Cpu.IsolatesPrograms)
                Instructions.InvalidatePcid((ulong)X64RootPair.ProgramPcid(asid));
        }

        public static void InvalidateAsidEverywhere(int asid) => InvalidateAsidLocal(asid);

        // Instruction fetch is coherent with stores, so all that is left is what a CPU has decoded already. A serialising instruction
        // drops that (Intel SDM Vol. 3A, 11.1.3 and 11.3); SYSRET, which may be this CPU's way back to user mode, is none.
        public static void CleanInstructions(ulong address, ulong bytes)
        {
        }

        public static void SynchroniseInstructions()
        {
            CpuidResult unused;
            Instructions.Cpuid(0, 0, &unused);
        }

        public static bool SynchronisesInstructionsEverywhere => true;

        // The PAT is a per-CPU MSR (#24).
        public static void InitialiseCpu()
        {
            if (X64PageTableFormat.PageAttributeTable)
                Instructions.WriteMsr(MsrPat, PatLayout);
        }

        // x64 has no broadcast invalidation: the kernel sends each CPU an IPI.
        public static bool InvalidatesEverywhere => false;

        public static void InvalidateEverywhere(VirtAddr virtualAddress) => InvalidateLocal(virtualAddress);
    }
}
