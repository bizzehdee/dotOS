/*
 * x86 port I/O for drivers (#54): in and out on the ports the kernel opened to this process (IoPortGrant); any other
 * port faults. C# has no way to express in and out, so these stay assembly. System V: the port in edi, the value in esi.
 * A read leaves the bits above its width as they were: the C# side (Ports.cs) narrows the result.
 */

    .macro PORT_IN name, register
    .global \name
    .type \name, @function
\name:
    mov %edi, %edx
    in %dx, \register
    ret
    .size \name, . - \name
    .endm

    .macro PORT_OUT name, register
    .global \name
    .type \name, @function
\name:
    mov %edi, %edx
    mov %esi, %eax
    out \register, %dx
    ret
    .size \name, . - \name
    .endm

    .text
    PORT_IN dk_inb, %al
    PORT_OUT dk_outb, %al
    PORT_IN dk_inw, %ax
    PORT_OUT dk_outw, %ax
    PORT_IN dk_inl, %eax
    PORT_OUT dk_outl, %eax
