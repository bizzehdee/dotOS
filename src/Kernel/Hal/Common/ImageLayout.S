/*
 * Addresses only the linker knows, gathered in one block that each entry stub passes to kmain as its
 * second argument. Hal/Common/ImageLayout.cs mirrors the layout field for field.
 */

    .section .rodata
    .balign 8
    .global dk_image_layout
dk_image_layout:
    .quad dk_boot_stack_base
    .quad dk_boot_stack_top
    .quad dk_text_start
    .quad dk_text_end
    .quad dk_eh_frame_start
    .quad dk_eh_frame_end
    .quad dk_rodata_start
    .quad dk_rodata_end
    .quad dk_data_start
    .quad dk_data_end
    .quad dk_read_only_after_boot_start
    .quad dk_read_only_after_boot_end
    .quad __ReadyToRunHeader
    .quad __security_cookie
    .quad dk_emergency_stack_base
    .quad dk_emergency_stack_top
    .quad dk_linked_text_start
    .size dk_image_layout, . - dk_image_layout
