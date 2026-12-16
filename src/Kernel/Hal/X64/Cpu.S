/* x64 instructions the C# HAL calls through [RuntimeImport]. System V calling convention. */

    .text

/* void dk_outb(ushort port, byte value) */
    .global dk_outb
    .type dk_outb, @function
dk_outb:
    mov %edi, %edx
    mov %esi, %eax
    outb %al, %dx
    ret
    .size dk_outb, . - dk_outb

/* byte dk_inb(ushort port) */
    .global dk_inb
    .type dk_inb, @function
dk_inb:
    mov %edi, %edx
    xor %eax, %eax
    inb %dx, %al
    ret
    .size dk_inb, . - dk_inb

/* void dk_halt_forever(void): interrupts off, then halt; never returns. */
    .global dk_halt_forever
    .type dk_halt_forever, @function
dk_halt_forever:
1:  cli
    hlt
    jmp 1b
    .size dk_halt_forever, . - dk_halt_forever
