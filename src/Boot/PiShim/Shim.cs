using System.Runtime.InteropServices;
using DotKernel.Hal.Arm64;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Limine;
using DotKernel.Hal.Paging;

namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// Starts the kernel on a Raspberry Pi 3 or Zero 2 W as Limine does elsewhere (#128): the same page tables, the same answers to its requests, the
    /// same state of the CPUs. Entry.S has set the MMU up with every physical address as it is, for as long as this runs.
    /// </summary>
    internal static unsafe class Shim
    {
        private const ulong PageBytes = 4096;
        private const ulong Block2M = 2UL << 20;
        private const ulong Block1G = 1UL << 30;

        // The direct map starts on a random GiB in the lowest quarter of the kernel's half, as Limine has it.
        private const ulong FirstDirectMap = 0xFFFF_8000_0000_0000;
        private const int DirectMapRandomBits = 15;

        private const ulong TopOfMemoryBytes = 2UL << 30;           // where the kernel may go: all above 0xFFFF_FFFF_8000_0000

        private const ulong StackBytes = 64 * 1024;                 // Limine's
        private const ulong MaxDeviceTreeBytes = 1UL << 20;
        private const ulong CpuStartMicroseconds = 1_000_000;
        private const uint Started = 1;

        private static MemoryLayout s_memory;
        private static ulong s_directMap = FirstDirectMap;

        [UnmanagedCallersOnly(EntryPoint = "pi_main")]
        private static void Main(byte* deviceTree, ulong image, ulong imageEnd, byte* kernelFile, ulong kernelBytes)
        {
            if (!FlattenedDeviceTree.TryOpen(deviceTree, MaxDeviceTreeBytes, out var tree))
                Machine.Hang();                                     // and nothing to say it on
            var mailbox = new Mailbox(tree);
            SerialLine.Initialise(tree, mailbox);
            CardPins.Initialise(tree);
            SerialLine.Write("\r\ndotOS on ");
            if (tree.TryGetRoot(out var root) && tree.TryGetProperty(root, "model", out var model, out var modelLength))
                SerialLine.Write(model, modelLength);
            SerialLine.Write("\r\n");
            if (!mailbox.TryPowerUsb())
                SerialLine.Write("the firmware does not switch USB on\r\n");

            // What is where.
            DescribeMemory(tree, root);
            s_memory.Take(image, imageEnd - image, MemoryMapEntryType.BootloaderReclaimable);
            s_memory.Take((ulong)deviceTree, tree.UsedSize, MemoryMapEntryType.BootloaderReclaimable);
            var hasInitrd = TryFindInitrd(tree, out var initrd, out var initrdBytes);
            if (hasInitrd)
                s_memory.Take(initrd, initrdBytes, MemoryMapEntryType.BootloaderReclaimable);
            var hasFramebuffer = mailbox.TryGetFramebuffer(out var framebuffer);
            if (hasFramebuffer)
                s_memory.Take(framebuffer.Address, framebuffer.Bytes, MemoryMapEntryType.Framebuffer);

            // The kernel, moved.
            if (!KernelImage.TryRead(kernelFile, kernelBytes, out var kernel))
                Stop("the kernel in this image is damaged");
            ulong slide = 0;
            if (Seed.TryTake(tree, out var seed))
            {
                // From the two ends of the number: programs see neither, and one does not give the other away.
                s_directMap += (seed >> (64 - DirectMapRandomBits)) * Block1G;
                slide = (seed & (ulong.MaxValue >> DirectMapRandomBits)) % ((TopOfMemoryBytes - kernel.SpanBytes) / kernel.Alignment + 1) * kernel.Alignment;
            }
            else
                SerialLine.Write("no random numbers: the kernel is where everybody expects it\r\n");
            var loaded = Allocate(kernel.SpanBytes, kernel.Alignment, MemoryMapEntryType.ExecutableAndModules);
            Requests* requests = null;
            if (!kernel.TryLoad((byte*)loaded, slide) || !kernel.TryFindRequests((byte*)loaded, out requests))
                Stop("the kernel in this image is damaged");
            Machine.SynchroniseCode(loaded, kernel.SpanBytes);

            var stack = Allocate(StackBytes, PageBytes, MemoryMapEntryType.BootloaderReclaimable) + StackBytes + s_directMap;
            var answers = new Answers(Allocate(Answers.Bytes, PageBytes, MemoryMapEntryType.BootloaderReclaimable), s_directMap);
            var cpus = FindCpus(tree, &answers);

            // From here on the tables are all that is still allocated, and they are of a kind that is mapped already.
            var tables = MapKernel(kernel, loaded, slide);
            MapMemory(tables);
            Machine.UseKernelTables(tables.Value);
            StartCpus(cpus, tables);

            answers.Hhdm(requests);
            answers.FirmwareType(requests);
            answers.DeviceTree(requests, deviceTree);
            answers.CommandLine(requests, tree);
            answers.Kernel(requests, tree, kernelFile, kernelBytes);
            if (hasInitrd)
                answers.Initrd(requests, initrd, initrdBytes);
            if (hasFramebuffer)
                answers.Framebuffer(requests, framebuffer);
            answers.Cpus(requests, cpus, Machine.ReadMpidr());
            answers.MemoryMap(requests, s_memory);
            answers.BaseRevision(requests);
            if (answers.IsFull || s_memory.IsFull)
                Stop("the memory map is too long");
            Machine.EnterKernel(kernel.EntryAt(slide), stack);
        }

        /// <summary>Any exception, from Entry.S.</summary>
        [UnmanagedCallersOnly(EntryPoint = "pi_fault")]
        private static void Fault(ulong syndrome, ulong address, ulong fault)
        {
            SerialLine.Write("\r\nboot stopped: exception, ESR ");
            SerialLine.WriteHex(syndrome);
            SerialLine.Write(" at ");
            SerialLine.WriteHex(address);
            SerialLine.Write(" of kernel8.elf, FAR ");
            SerialLine.WriteHex(fault);
            SerialLine.Write("\r\n");
            Machine.Hang();
        }

        private static void Stop(string reason)
        {
            SerialLine.Write("boot stopped: ");
            SerialLine.Write(reason);
            SerialLine.Write("\r\n");
            Machine.Hang();
        }

        private static ulong Allocate(ulong bytes, ulong alignment, MemoryMapEntryType type)
        {
            if (!s_memory.TryAllocate(bytes, alignment, type, out var address))
                Stop("not enough memory");
            return address;
        }

        // The memory nodes, less what the firmware and the tree keep. The first page has the loops of the other CPUs, which it reserves.
        private static void DescribeMemory(FlattenedDeviceTree tree, DeviceTreeNode root)
        {
            var addressCells = Cells(tree, root, "#address-cells", 2);
            var sizeCells = Cells(tree, root, "#size-cells", 1);
            for (var i = 0; tree.TryGetChild(root, i, out var node, out _); i++)
            {
                if (!IsText(tree, node, "device_type", "memory"))
                    continue;
                for (var entry = 0; tree.TryReadReg(node, entry, addressCells, sizeCells, out var address, out var size); entry++)
                    s_memory.AddUsable(address, size);
            }

            for (var i = 0; tree.TryGetReservation(i, out var address, out var size); i++)
                s_memory.Take(address, size, MemoryMapEntryType.Reserved);
            if (!tree.TryFindTopLevelNode("reserved-memory", out var reserved))
                return;
            addressCells = Cells(tree, reserved, "#address-cells", 2);
            sizeCells = Cells(tree, reserved, "#size-cells", 1);
            for (var i = 0; tree.TryGetChild(reserved, i, out var node, out _); i++)
            {
                for (var entry = 0; tree.TryReadReg(node, entry, addressCells, sizeCells, out var address, out var size); entry++)
                    s_memory.Take(address, size, MemoryMapEntryType.Reserved);
            }
        }

        private static bool TryFindInitrd(FlattenedDeviceTree tree, out ulong start, out ulong bytes)
        {
            start = bytes = 0;
            if (!tree.TryFindTopLevelNode("chosen", out var chosen)
                || !TryReadNumber(tree, chosen, "linux,initrd-start", out start) || !TryReadNumber(tree, chosen, "linux,initrd-end", out var end)
                || end <= start)
                return false;
            bytes = end - start;
            return true;
        }

        private static PhysAddr MapKernel(KernelImage kernel, ulong loaded, ulong slide)
        {
            if (!PageTableEditor<Arm64PageTableFormat>.TryCreateRoot(TableMemory, out var root))
                Stop("not enough memory");
            for (var i = 0; kernel.TryGetSegment(i, out var offset, out var bytes, out var flags); i++)
            {
                for (ulong at = offset; at < offset + bytes; at += PageBytes)
                    Map(root, kernel.First + slide + at, loaded + at, flags, PageSize.Size4K);
            }

            return root;
        }

        // The direct map: all but what is reserved. It goes by the layout from before the tables, which come out of usable memory and are mapped alike.
        private static void MapMemory(PhysAddr root)
        {
            var before = s_memory;
            for (var i = 0; i < before.Count; i++)
            {
                var entry = before[i];
                if (entry.Type == MemoryMapEntryType.Reserved)
                    continue;
                var flags = PageFlags.Read | PageFlags.Write;
                if (entry.Type == MemoryMapEntryType.Framebuffer)
                    flags |= PageFlags.CacheWriteCombining;
                var end = entry.Base + entry.Length;
                for (var at = entry.Base; at < end;)
                {
                    var size = PageSize.Size4K;
                    var bytes = PageBytes;
                    if ((at & (Block1G - 1)) == 0 && end - at >= Block1G)
                    {
                        size = PageSize.Size1G;
                        bytes = Block1G;
                    }
                    else if ((at & (Block2M - 1)) == 0 && end - at >= Block2M)
                    {
                        size = PageSize.Size2M;
                        bytes = Block2M;
                    }

                    Map(root, s_directMap + at, at, flags, size);
                    at += bytes;
                }
            }

            // What Limine does not have: the kernel's console, until it has tables of its own.
            if (SerialLine.Registers != 0)
                Map(root, s_directMap + SerialLine.Registers, SerialLine.Registers, PageFlags.Read | PageFlags.Write | PageFlags.CacheDevice, PageSize.Size4K);
        }

        private static void Map(PhysAddr root, ulong address, ulong physical, PageFlags flags, PageSize size)
        {
            if (PageTableEditor<Arm64PageTableFormat>.Map(TableMemory, root, new VirtAddr(address), new PhysAddr(physical), flags, size) != MapResult.Mapped)
                Stop("the page tables could not be made");
        }

        private static PageTableMemory TableMemory => new(0, &AllocateTable, &FreeTable);

        private static ulong AllocateTable()
        {
            var table = Allocate(PageBytes, PageBytes, MemoryMapEntryType.BootloaderReclaimable);
            for (ulong i = 0; i < PageBytes / 8; i++)
                ((ulong*)table)[i] = 0;
            return table;
        }

        private static void FreeTable(ulong table) => s_memory.Take(table, PageBytes, MemoryMapEntryType.Usable);

        // This CPU first; the others only once they answer.
        private static CpuList FindCpus(FlattenedDeviceTree tree, Answers* answers)
        {
            var list = default(CpuList);
            var own = Machine.ReadMpidr() & CpuList.AffinityMask;
            list.Add(answers->NewCpu(own), 0, 0);
            if (!tree.TryFindTopLevelNode("cpus", out var cpus))
                return list;
            var cells = Cells(tree, cpus, "#address-cells", 2);
            for (var i = 0; !list.IsFull && tree.TryGetChild(cpus, i, out var node, out var name); i++)
            {
                if (!name.IsCpu || !tree.TryReadReg(node, 0, cells, 0, out var id, out _) || id == own
                    || !IsText(tree, node, "enable-method", "spin-table") || !TryReadNumber(tree, node, "cpu-release-addr", out var release) || release == 0)
                    continue;
                list.Add(answers->NewCpu(id), release, Allocate(StackBytes, PageBytes, MemoryMapEntryType.BootloaderReclaimable) + StackBytes);
            }

            return list;
        }

        // One after the other: each reads its own from the one place. They then wait for the kernel, in this image and with these tables.
        private static void StartCpus(CpuList cpus, PhysAddr tables)
        {
            for (var i = 1; i < cpus.Count; i++)
            {
                var next = Machine.NextCpuAddress();
                next->RootThenStarted = tables.Value;
                next->Stack = cpus.Stack(i) + s_directMap;
                next->Info = cpus.Info(i) + s_directMap;
                Machine.Clean((ulong)next, (ulong)sizeof(Machine.NextCpu));
                *(ulong*)cpus.Release(i) = Machine.SecondaryAddress();
                Machine.Clean(cpus.Release(i), sizeof(ulong));
                Machine.WakeOthers();

                // One that came later would run in memory that the kernel has taken back.
                var deadline = Machine.Deadline(CpuStartMicroseconds);
                while (Machine.Read32((ulong)next) != Started)
                {
                    if (Machine.IsPast(deadline))
                        Stop("a CPU did not start");
                }
            }
        }

        private static uint Cells(FlattenedDeviceTree tree, DeviceTreeNode node, string name, uint standard) =>
            tree.TryReadCell(node, name, 0, out var cells) ? cells : standard;

        // One cell or two: the firmware and QEMU differ.
        private static bool TryReadNumber(FlattenedDeviceTree tree, DeviceTreeNode node, string name, out ulong value)
        {
            value = 0;
            if (!tree.TryReadCell(node, name, 0, out var first))
                return false;
            value = tree.TryReadCell(node, name, 1, out var second) ? ((ulong)first << 32) | second : first;
            return true;
        }

        private static bool IsText(FlattenedDeviceTree tree, DeviceTreeNode node, string name, string expected)
        {
            if (!tree.TryGetProperty(node, name, out var value, out var length) || length != (uint)expected.Length + 1)
                return false;
            for (var i = 0; i < expected.Length; i++)
            {
                if (value[i] != (byte)expected[i])
                    return false;
            }

            return true;
        }
    }
}
