using DotKernel.Abi;
using DotKernel.Core.Mm;
using DotKernel.Core.Security;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Elf
{
    /// <summary>
    /// Loads a static PIE into a fresh process (#30, Init only: later processes are loaded in user mode by the Process
    /// subsystem). Every byte lands in the process's own frames: segments mapped with their permissions and filled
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

        /// <summary>A name for each <see cref="ElfLoadError"/>, for the boot log. <see cref="ElfLoadError.TooSmall"/> also stands for a file the initrd does not hold.</summary>
        public static string Describe(ElfLoadError error) => error switch
        {
            ElfLoadError.None => "loaded",
            ElfLoadError.TooSmall => "too small for an ELF header",
            ElfLoadError.NotElf64LittleEndian => "not a little-endian ELF64 file",
            ElfLoadError.NotPositionIndependent => "not a position-independent executable",
            ElfLoadError.WrongMachine => "built for another machine",
            ElfLoadError.WrongFlags => "ELF flags this machine does not run",
            ElfLoadError.BadProgramHeaders => "bad program headers",
            ElfLoadError.UnsupportedSegment => "a segment type the loader does not handle",
            ElfLoadError.NeedsInterpreter => "needs an interpreter",
            ElfLoadError.ExecutableStack => "asks for an executable stack",
            ElfLoadError.TooManySegments => "too many loadable segments",
            ElfLoadError.SegmentOutsideFile => "a segment lies outside the file",
            ElfLoadError.SegmentMisaligned => "a segment is misaligned",
            ElfLoadError.SegmentsOverlap => "segments overlap or are out of order",
            ElfLoadError.WritableAndExecutable => "a segment is writable and executable",
            ElfLoadError.TooLarge => "too large",
            ElfLoadError.NoLoadableSegment => "no loadable segment",
            ElfLoadError.EntryNotExecutable => "the entry point is not in executable code",
            ElfLoadError.BadDynamic => "a bad dynamic section",
            ElfLoadError.UnsupportedDynamicTag => "needs dynamic linking",
            ElfLoadError.UnsupportedRelocation => "a relocation the loader does not apply",
            ElfLoadError.RelocationOutsideWritable => "a relocation outside writable data",
            ElfLoadError.BadTls => "a bad TLS template",
            ElfLoadError.BadRelro => "a bad RELRO range",
            ElfLoadError.BadLoadAddress => "does not fit at its load address",
            ElfLoadError.OutOfMemory => "out of memory",
            _ => "?",
        };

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

            return space.Fill(loadBase + virtualAddress, file + image.SegmentFileOffset(i), image.SegmentFileBytes(i))
                ? ElfLoadError.None
                : ElfLoadError.OutOfMemory;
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
