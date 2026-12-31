/*
 * Room for the instructions that tools/CortexA53 moves after linking, out of the way of two faults of the Cortex-A53 (#244): 128 of them,
 * each with its branch back. In the kernel, the user programs and the Raspberry Pi's boot shim. What is not used stops whoever gets there.
 */

    .text
    .balign 8
    .global dk_a53_veneers
dk_a53_veneers:
    .fill 256, 4, 0xd4200000                /* brk #0 */
    .global dk_a53_veneers_end
dk_a53_veneers_end:
