using DotKernel.Abi;
using DotKernel.Core.Mm;
using DotKernel.Core.Security;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Elf
{
    /// <summary>
    /// Loads a static PIE into a fresh process (#30, Init only: every other process is loaded in user mode by the user
    /// runtime's loader, #48, which shares this loader's pure parts). Every byte lands in the process's own frames: segments mapped with their permissions and filled
    /// through the direct map, relocated, then pages wholly inside RELRO left read-only; a stack with an unmapped guard
    /// page below it; the initial thread's TLS block below that guard; and the <see cref="StartInfo"/> at the stack's
    /// top. The space has never run, so no TLB holds any of it.
    /// </summary>
    internal static unsafe class ElfLoader
    {
        public const ulong StackBytes = 256 * 1024;
        private const ulong PageBytes = ElfImage.PageBytes;

        public static ElfLoadError Load(Process process, byte* file, ulong length, ulong loadBase, ulong stackTop, byte* arguments, int argumentsLength, out UserStart start)
        {
            start = default;
            var rules = HalContext.ElfRules;
            var error = ElfImage.Parse(file, length, rules, out var image);
            if (error != ElfLoadError.None)
                return error;

            var space = process.Space;
            var stackLow = stackTop - StackBytes;
            var spanPages = (image.SpanEnd - image.SpanStart) / PageBytes;
            if ((loadBase & (PageBytes - 1)) != 0 || (stackTop & (PageBytes - 1)) != 0
                || !UserRange.ContainsPages(loadBase + image.SpanStart, spanPages, HalMmu.UserLimit)
                || !UserRange.ContainsPages(stackLow, StackBytes / PageBytes, HalMmu.UserLimit)
                || loadBase + image.SpanEnd > stackLow - 2 * PageBytes)
                return ElfLoadError.BadLoadAddress;

            for (var i = 0; i < image.SegmentCount; i++)
            {
                error = LoadSegment(space, file, image, i, loadBase);
                if (error != ElfLoadError.None)
                    return error;
            }

            for (ulong i = 0; i < image.RelocationCount; i++)
            {
                image.Relocation(i, out var offset, out var addend);
                var value = loadBase + addend;
                if (!space.Fill(loadBase + offset, (byte*)&value, sizeof(ulong)))
                    return ElfLoadError.RelocationOutsideWritable;
            }

            if (space.MapZeroed(new VirtAddr(stackLow), StackBytes / PageBytes, PageFlags.Read | PageFlags.Write) != MapResult.Mapped)
                return ElfLoadError.OutOfMemory;

            ulong threadPointer = 0;
            if (image.HasTls)
            {
                error = LoadTls(space, file, image, rules, stackLow, out threadPointer);
                if (error != ElfLoadError.None)
                    return error;
            }

            StartInfo info = default;
            info.Magic = StartInfo.ExpectedMagic;
            info.Version = StartInfo.CurrentVersion;
            info.ImageBase = loadBase + image.SpanStart;
            info.StackLow = stackLow;
            info.StackHigh = stackTop;
            info.ThreadPointer = threadPointer;
            info.AddressBits = (ulong)Aslr.AddressBits(HalMmu.UserLimit);
            *(ulong*)info.Random = KernelRandom.Next();
            *(ulong*)(info.Random + 8) = KernelRandom.Next();
            var count = argumentsLength < StartInfo.ArgumentsCapacity ? argumentsLength : StartInfo.ArgumentsCapacity;
            for (var i = 0; i < count; i++)
                info.Arguments[i] = (byte)arguments[i];
            info.ArgumentsLength = (ulong)count;

            var infoAddress = (stackTop - (ulong)sizeof(StartInfo)) & ~15UL;
            if (!space.Fill(infoAddress, (byte*)&info, (ulong)sizeof(StartInfo)))
                return ElfLoadError.OutOfMemory;

            start = new UserStart(loadBase + image.Entry, infoAddress, infoAddress, threadPointer);
            return ElfLoadError.None;
        }

        // One segment's pages, each with the segment's permissions, read-only when wholly inside RELRO (as glibc
        // protects [start, end) rounded down), then its file bytes. The rest stays zero.
        private static ElfLoadError LoadSegment(AddressSpace space, byte* file, in ElfImage image, int i, ulong loadBase)
        {
            var virtualAddress = image.SegmentVirtual(i);
            var first = virtualAddress & ~(PageBytes - 1);
            var end = (virtualAddress + image.SegmentMemoryBytes(i) + PageBytes - 1) & ~(PageBytes - 1);
            var relroFirst = image.RelroStart & ~(PageBytes - 1);
            var relroEnd = image.RelroEnd & ~(PageBytes - 1);
            for (var page = first; page < end; page += PageBytes)
            {
                var flags = PageFlags.Read;
                if (image.SegmentExecutable(i))
                    flags |= PageFlags.Execute;
                if (image.SegmentWritable(i) && !(page >= relroFirst && page < relroEnd))
                    flags |= PageFlags.Write;
                if (space.MapZeroed(new VirtAddr(loadBase + page), 1, flags) != MapResult.Mapped)
                    return ElfLoadError.OutOfMemory;
            }

            if (!space.Fill(loadBase + virtualAddress, file + image.SegmentFileOffset(i), image.SegmentFileBytes(i)))
                return ElfLoadError.OutOfMemory;

            // Relocations only change writable segments, so this one's code is final (#116).
            if (image.SegmentExecutable(i) && !InstructionCache.Synchronise(space, new VirtAddr(loadBase + first), (end - first) / PageBytes))
                return ElfLoadError.OutOfMemory;
            return ElfLoadError.None;
        }

        // The initial thread's TLS block, in pages of its own below the stack's guard page, laid out by the
        // architecture's variant; on x64 the control block starts with its own address.
        private static ElfLoadError LoadTls(AddressSpace space, byte* file, in ElfImage image, in ElfRules rules, ulong stackLow, out ulong threadPointer)
        {
            threadPointer = 0;
            var layout = TlsLayout.Compute(rules.TlsAboveThreadPointer, rules.TlsControlBlockBytes, image.TlsMemoryBytes, image.TlsAlign);
            var pages = (layout.BlockBytes + layout.BlockAlign + PageBytes - 1) / PageBytes;
            var low = stackLow - PageBytes - pages * PageBytes;
            if (space.MapZeroed(new VirtAddr(low), pages, PageFlags.Read | PageFlags.Write) != MapResult.Mapped)
                return ElfLoadError.OutOfMemory;

            var block = (low + layout.BlockAlign - 1) & ~(layout.BlockAlign - 1);
            threadPointer = block + layout.ThreadPointerOffset;
            if (!space.Fill(block + layout.DataOffset, file + image.TlsFileOffset, image.TlsFileBytes))
                return ElfLoadError.OutOfMemory;
            if (!rules.TlsAboveThreadPointer && rules.TlsControlBlockBytes >= sizeof(ulong))
            {
                var self = threadPointer;
                if (!space.Fill(threadPointer, (byte*)&self, sizeof(ulong)))
                    return ElfLoadError.OutOfMemory;
            }

            return ElfLoadError.None;
        }
    }

    /// <summary>Where a loaded image's first thread starts: its pc, stack pointer, first argument and TLS register.</summary>
    internal readonly struct UserStart
    {
        public UserStart(ulong entry, ulong stackPointer, ulong argument, ulong threadPointer)
        {
            Entry = entry;
            StackPointer = stackPointer;
            Argument = argument;
            ThreadPointer = threadPointer;
        }

        public ulong Entry { get; }

        public ulong StackPointer { get; }

        public ulong Argument { get; }

        public ulong ThreadPointer { get; }
    }
}
