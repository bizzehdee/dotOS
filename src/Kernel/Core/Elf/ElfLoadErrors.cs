namespace DotKernel.Core.Elf
{
    /// <summary>
    /// What each <see cref="ElfLoadError"/> means, in words: for the kernel's boot log and for the user runtime's loader
    /// (#48), which reports why a program could not be started. Pure: compiled into the kernel, the user runtime and
    /// tests/Host.
    /// </summary>
    internal static class ElfLoadErrors
    {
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
            ElfLoadError.BadNote => "a bad note segment, or too many",
            ElfLoadError.BadLoadAddress => "does not fit at its load address",
            ElfLoadError.OutOfMemory => "out of memory",
            ElfLoadError.WrongSubsystem => "no note naming the API subsystem it was asked to run under",
            _ => "?",
        };
    }
}
