/*
 * The API subsystem an executable runs under (plan §2, "How an app gets its API subsystem"; #49): an ELF note
 * (gABI "Note Section") owned by "DotKernel", of type 1, whose descriptor is the subsystem's name. Every user image
 * build/build.sh links carries it; all of them are native today. lld puts it in a PT_NOTE segment, where the user
 * runtime's loader finds it (ElfImage.TryFindNote). Data only, the same on every architecture.
 */
#define NOTE_TYPE_SUBSYSTEM 1

    .section .note.dotkernel.subsystem, "a", %note
    .balign 4
    .long 2f - 1f                   /* namesz: "DotKernel" and its terminator */
    .long 4f - 3f                   /* descsz: "native" and its terminator */
    .long NOTE_TYPE_SUBSYSTEM
1:  .asciz "DotKernel"
2:  .balign 4
3:  .asciz "native"
4:  .balign 4
