/*
 * The stack-buffer overrun cookie ILC's code reads in every function with a stackalloc buffer (RyuJIT's
 * GS check). Core/Boot/StackCookie.cs replaces this value with one from the best entropy source early in
 * boot; the page is mapped read-only once the kernel's own page tables are active (common.ld).
 */

    .section .dk_read_only_after_boot, "aw"
    .balign 8
    .global __security_cookie
    .type __security_cookie, @object
__security_cookie:
    .quad 0x00002B992DDFA232
    .size __security_cookie, . - __security_cookie
