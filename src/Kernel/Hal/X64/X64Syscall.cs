using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    // The syscall instruction (#28; Intel SDM Vol. 2B, SYSCALL and SYSRET). The entry stub, dk_x64_syscall_entry in
    // TrapEntry.S, builds an X64TrapFrame with vector 0x100, so a syscall reaches the kernel as any trap does.
    internal sealed unsafe class X64Syscall : IHalSyscall
    {
        /// <summary>The frame's vector for a syscall: above every IDT vector.</summary>
        public const ulong Vector = 0x100;

        private const uint MsrEfer = 0xC000_0080;
        private const uint MsrStar = 0xC000_0081;
        private const uint MsrLstar = 0xC000_0082;
        private const uint MsrFmask = 0xC000_0084;
        private const ulong EferSyscallEnable = 1UL << 0;

        // STAR[47:32]: SYSCALL's CS (SS is + 8): the kernel's 0x08 and 0x10. STAR[63:48]: SYSRET's base; 64-bit
        // SYSRET takes SS from base + 8 and CS from base + 16: 0x1B and 0x23 (X64Trap's GDT). The base has RPL 3 itself:
        // Intel's CPUs force it in SS, AMD's do not (#238).
        private const ulong Star = (0x13UL << 48) | (0x08UL << 32);

        // RFLAGS bits SYSCALL clears: TF (8), IF (9), DF (10), NT (14), AC (18).
        private const ulong FlagsCleared = (1UL << 8) | (1UL << 9) | (1UL << 10) | (1UL << 14) | (1UL << 18);

        private X64Syscall()
        {
        }

        public static void InitialiseCpu()
        {
            Instructions.WriteMsr(MsrStar, Star);
            Instructions.WriteMsr(MsrLstar, Instructions.SyscallEntryAddress());
            Instructions.WriteMsr(MsrFmask, FlagsCleared);
            Instructions.WriteMsr(MsrEfer, Instructions.ReadMsr(MsrEfer) | EferSyscallEnable);
        }

        public static ulong Number(TrapFrame* frame) => ((X64TrapFrame*)frame)->Rax;

        public static ulong Argument(TrapFrame* frame, int index)
        {
            var f = (X64TrapFrame*)frame;
            return index switch
            {
                0 => f->Rdi,
                1 => f->Rsi,
                2 => f->Rdx,
                3 => f->R10,
                4 => f->R8,
                5 => f->R9,
                _ => 0,
            };
        }

        public static void SetResult(TrapFrame* frame, ulong status, ulong value)
        {
            var f = (X64TrapFrame*)frame;
            f->Rax = status;
            f->Rdx = value;
        }

        // The saved rip is the instruction after syscall.
        public static void ResumeAfterSyscall(TrapFrame* frame)
        {
        }

        // The syscall stub's own order for a message: rax, rdx, then rdi, rsi, r10, r8, r9.
        public static void SetReturn(TrapFrame* frame, int index, ulong value)
        {
            var f = (X64TrapFrame*)frame;
            switch (index)
            {
                case 0: f->Rax = value; break;
                case 1: f->Rdx = value; break;
                case 2: f->Rdi = value; break;
                case 3: f->Rsi = value; break;
                case 4: f->R10 = value; break;
                case 5: f->R8 = value; break;
                case 6: f->R9 = value; break;
            }
        }
    }
}
