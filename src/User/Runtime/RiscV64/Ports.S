/*
 * No I/O ports on this architecture (#54): every x86 port I/O entry point branches to the runtime's failure path, so a
 * program calling one ends with a message instead of failing to link.
 */

    .text
    .global dk_inb, dk_outb, dk_inw, dk_outw, dk_inl, dk_outl
    .type dk_inb, @function
dk_inb:
dk_outb:
dk_inw:
dk_outw:
dk_inl:
dk_outl:
    tail dk_no_port_io
    .size dk_inb, . - dk_inb
