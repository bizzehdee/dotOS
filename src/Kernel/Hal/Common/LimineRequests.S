/*
 * The Limine boot protocol requests (limine-protocol, base revision 6), assembled for every
 * architecture. Limine only reads requests between the start and end markers, and writes its answers
 * into them before jumping to _start, so they live in writable sections. The linker scripts keep the
 * three sections together and in this order. Hal/Common/Limine/Requests.cs mirrors the layout.
 */

    .section .limine_requests_start, "aw"
    .balign 8
    .quad 0xf6b8f4b39de7d1ae, 0xfab91a6940fcb9cf, 0x785c6ed015d3e316, 0x181e920a7852b9d9

    .section .limine_requests, "aw"
    .balign 8
    .global dk_limine_requests
dk_limine_requests:
    /* Base revision tag, requesting revision 6. */
    .quad 0xf9562b2d5c95a6c8, 0x6a7b384944536bdc, 6
    /* Executable Command Line request: id[4], revision, response. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x4b161536e598651e, 0xb390ad4a2f1f303a
    .quad 0
    .quad 0
    /* Firmware Type request: id[4], revision, response. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x8c2f75d90bef28a8, 0x7045a4688eac00c3
    .quad 0
    .quad 0
    /* Memory Map request: id[4], revision, response. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x67cf3d9d378a806f, 0xe304acdfc50c3c62
    .quad 0
    .quad 0
    /* Executable File request: id[4], revision, response. The panic reads the kernel's own
       symbol table from the file it reports. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0xad97e90e83f1ed67, 0x31eb5d1c5ff23b69
    .quad 0
    .quad 0
    /* HHDM request: id[4], revision, response. The offset of the higher-half direct map. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x48dcf1cb8ad2b852, 0x63984e959a98244b
    .quad 0
    .quad 0
    /* Device Tree Blob request: id[4], revision, response. riscv64 reads the CPU's ISA from it. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0xb40ddb48fb54bac7, 0x545081493f81ffb7
    .quad 0
    .quad 0
    /* RISC-V BSP Hart ID request: id[4], revision, response. Only riscv64 gets an answer. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x1369359f025525f9, 0x2ff2a56178391bb6
    .quad 0
    .quad 0
    /* RSDP request: id[4], revision, response. Where the ACPI tables start (x64, arm64). */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0xc5e77b6b397e7b43, 0x27637845accdcf3c
    .quad 0
    .quad 0
    /* MP request: id[4], revision, response, flags. Limine starts the other CPUs and parks them until
       the kernel writes their goto_address (#24). On x64, flag 0 asks for x2APIC when the CPU has it,
       which is the mode X64Irq chooses too; other architectures define no flag. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x95a67b819a1b857e, 0xa0b61b723b6a73e0
    .quad 0
    .quad 0
#if defined(__x86_64__)
    .quad 1
#else
    .quad 0
#endif
    /* Module request: id[4], revision, response (#30). limine.conf loads initrd.tar as a module; revision 0 asks
       for no internal modules. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x3e7e279702be32af, 0xca1c4f3bd1280cee
    .quad 0
    .quad 0
    /* Framebuffer request: id[4], revision, response (#55), for the user-mode BootFramebuffer driver. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x9d5827dcd881dd75, 0xa3148604f6fab11b
    .quad 0
    .quad 0
    /* Date-at-boot request: id[4], revision, response (#55), for the user-mode boot-clock driver. */
    .quad 0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x502746e184c088aa, 0xfbc5ec83e6327893
    .quad 0
    .quad 0
    .size dk_limine_requests, . - dk_limine_requests

    .section .limine_requests_end, "aw"
    .balign 8
    .quad 0xadc0e0531bb10d03, 0x9572709f31764c62
