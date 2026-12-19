namespace DotKernel.Core.Elf
{
    /// <summary>Why <see cref="ElfImage.Parse"/> refused a file (#30). Each one names the first rule the file broke.</summary>
    internal enum ElfLoadError
    {
        None,
        TooSmall,
        NotElf64LittleEndian,
        NotPositionIndependent,
        WrongMachine,
        WrongFlags,
        BadProgramHeaders,
        UnsupportedSegment,
        NeedsInterpreter,
        ExecutableStack,
        TooManySegments,
        SegmentOutsideFile,
        SegmentMisaligned,
        SegmentsOverlap,
        WritableAndExecutable,
        TooLarge,
        NoLoadableSegment,
        EntryNotExecutable,
        BadDynamic,
        UnsupportedDynamicTag,
        UnsupportedRelocation,
        RelocationOutsideWritable,
        BadTls,
        BadRelro,
        BadNote,

        // From the loader, once the file parsed.
        BadLoadAddress,
        OutOfMemory,
        WrongSubsystem,
    }
}
