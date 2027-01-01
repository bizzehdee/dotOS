using DotOS.Abi;
using DotKernel.Core.Debug;
using DotKernel.Core.Elf;
using DotKernel.Core.Security;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// Runs a program from the initrd as a process of its own (#30, #32): Init, and the syscall fuzzer in its test
    /// scenarios. The image base and stack top are randomised (<see cref="Aslr"/>). Returns how the process ended once
    /// its address space has been destroyed; a load that fails returns false with the loader's reason.
    /// </summary>
    internal static unsafe class UserProgram
    {
        [KernelAllocates]
        public static bool Run(string name, byte* arguments, int argumentsLength, out ProcessExit exit, out ElfLoadError error) =>
            Run(name, arguments, argumentsLength, 0, 0, 0, out exit, out error);

        /// <summary>
        /// As <see cref="Run(string, byte*, int, out ProcessExit, out ElfLoadError)"/>, with a root quota of
        /// <paramref name="memory"/> bytes, <paramref name="threads"/> and <paramref name="capabilities"/> (#38; 0 for
        /// QuotaPolicy's).
        /// </summary>
        [KernelAllocates]
        public static bool Run(string name, byte* arguments, int argumentsLength, ulong memory, ulong threads, uint capabilities, out ProcessExit exit, out ElfLoadError error)
        {
            exit = default;
            if (!Start(name, arguments, argumentsLength, null, Rights.None, 0, null, Rights.None, memory, threads, capabilities, out var process, out var thread, out error))
                return false;
            exit = Wait(process, thread);
            return true;
        }

        /// <summary>
        /// Loads and starts the program without waiting for it. <paramref name="grant"/>, if not null, becomes its fourth
        /// initial handle with <paramref name="rights"/> and <paramref name="badge"/> (a kernel test's shared endpoint, #35).
        /// </summary>
        [KernelAllocates]
        public static bool Start(string name, byte* arguments, int argumentsLength, Caps.KernelObject grant, Rights rights, ulong badge,
            out Process process, out Threading.KernelThread thread, out ElfLoadError error) =>
            Start(name, arguments, argumentsLength, grant, rights, badge, null, Rights.None, 0, 0, 0, out process, out thread, out error);

        /// <summary>As the other overload, and <paramref name="extra"/>, if not null, as its fifth initial handle with <paramref name="extraRights"/> (#40).</summary>
        [KernelAllocates]
        public static bool Start(string name, byte* arguments, int argumentsLength, Caps.KernelObject grant, Rights rights, ulong badge,
            Caps.KernelObject extra, Rights extraRights, out Process process, out Threading.KernelThread thread, out ElfLoadError error) =>
            Start(name, arguments, argumentsLength, grant, rights, badge, extra, extraRights, 0, 0, 0, out process, out thread, out error);

        /// <summary>As the other overloads, with a root quota (#38; a 0 part takes QuotaPolicy's).</summary>
        [KernelAllocates]
        public static bool Start(string name, byte* arguments, int argumentsLength, Caps.KernelObject grant, Rights rights, ulong badge,
            Caps.KernelObject extra, Rights extraRights, ulong memory, ulong threads, uint capabilities,
            out Process process, out Threading.KernelThread thread, out ElfLoadError error) =>
            Start(name, arguments, argumentsLength, grant, rights, badge, extra, extraRights, memory, threads, capabilities, false, out process, out thread, out error);

        /// <summary>
        /// Init's start (#48): as <see cref="Run(string, byte*, int, out ProcessExit, out ElfLoadError)"/>, and a copy of the
        /// initrd, which Init loads programs from, as its fourth initial handle, with Read only; and the hardware root (#54)
        /// as its fifth. Its start information names the partition the kernel came from (#77).
        /// </summary>
        [KernelAllocates]
        public static bool RunWithInitrd(string name, byte* arguments, int argumentsLength, out ProcessExit exit, out ElfLoadError error)
        {
            exit = default;
            if (!Start(name, arguments, argumentsLength, null, Rights.None, 0, null, Rights.None, 0, 0, 0, true, out var process, out var thread, out error))
                return false;
            exit = Wait(process, thread);
            return true;
        }

        [KernelAllocates]
        private static bool Start(string name, byte* arguments, int argumentsLength, Caps.KernelObject grant, Rights rights, ulong badge,
            Caps.KernelObject extra, Rights extraRights, ulong memory, ulong threads, uint capabilities, bool giveInitrd,
            out Process process, out Threading.KernelThread thread, out ElfLoadError error)
        {
            process = null;
            thread = null;
            error = ElfLoadError.None;
            if (!Initrd.TryFind(name, out var file, out var size))
            {
                error = ElfLoadError.TooSmall;
                return false;
            }

            process = Process.TryCreate(name);
            if (process == null)
            {
                error = ElfLoadError.OutOfMemory;
                return false;
            }

            // Its root quota, before anything is mapped: the image, stack and page tables are charged to it (#38).
            if (capabilities != 0)
                process.Capabilities.TrySetLimit(capabilities);
            process.AttachQuota(QuotaPolicy.CreateRoot(process, memory != 0 ? memory : QuotaPolicy.RootMemoryBytes(), threads != 0 ? threads : QuotaPolicy.RootThreads));

            var bits = Aslr.AddressBits(HalMmu.UserLimit);
            var loadBase = Aslr.ImageBase(KernelRandom.Next(), bits);
            var stackTop = Aslr.StackTop(KernelRandom.Next(), bits);
            error = ElfLoader.Load(process, file, size, loadBase, stackTop, arguments, argumentsLength, out var start);
            if (error != ElfLoadError.None)
            {
                Discard(process);
                return false;
            }

            if (!process.Quota.TryCharge(Caps.Charges.Thread, 1))
            {
                Discard(process);
                error = ElfLoadError.OutOfMemory;
                return false;
            }

            // Its copy of the initrd: made for it and charged to it, held only by the capability granted below.
            Mm.MemoryObject initrd = null;
            if (giveInitrd)
            {
                initrd = Initrd.TryCopyFor(process);
                if (initrd == null)
                {
                    Discard(process);
                    error = ElfLoadError.OutOfMemory;
                    return false;
                }

                grant = initrd;
                rights = Rights.Read | Rights.Transfer;      // Init passes it on to Process (#257)
                badge = 0;

                // And the root of hardware authority (#54), which Init passes to the Device subsystem alone, and with Read only to
                // the Log subsystem for the kernel's log ring (#60).
                extra = Hardware.HardwareRoot.Get();
                extraRights = Rights.Manage | Rights.Duplicate | Rights.Transfer | Rights.Revoke | Rights.Read;
            }

            thread = Scheduler.CreateUser(name, process.Space, start.Entry, start.StackPointer, start.Argument, start.ThreadPointer, process.Group);
            thread.AttachCharge(process.Quota, Caps.Charges.Thread, 1);
            process.Adopt(thread);
            var granted = GrantInitialCapabilities(process, thread, start.Argument, grant, rights, badge, extra, extraRights);
            initrd?.Release();
            if (granted && giveInitrd)
            {
                var volume = BootVolume.Id;
                granted = process.Space.Fill(start.Argument + StartInfo.BootVolumeOffset, (byte*)&volume, (ulong)sizeof(BootVolumeId));
            }

            if (!granted)
            {
                thread.Release();
                Discard(process);
                error = ElfLoadError.OutOfMemory;
                return false;
            }

            KernelLog.Write(name);
            KernelLog.Write(": process ");
            KernelLog.WriteDecimal(process.Id);
            KernelLog.Write(", loaded at ");
            KernelLog.WriteHex(loadBase, 16);
            KernelLog.Write(", entry ");
            KernelLog.WriteHex(start.Entry, 16);
            KernelLog.Write(", stack top ");
            KernelLog.WriteHex(stackTop, 16);
            KernelLog.Write(", ");
            KernelLog.WriteDecimal(process.Space.MappedPages);
            KernelLog.WriteLine(" pages");
            Scheduler.Start(thread);
            return true;
        }

        /// <summary>
        /// Waits until every thread of a program <see cref="Start"/> started has gone and the process reaper has reclaimed it
        /// (#115), gives up the references Start returned, and returns how it ended.
        /// </summary>
        public static ProcessExit Wait(Process process, Threading.KernelThread thread)
        {
            process.WaitUntilEnded();
            var exit = process.Exit;
            Scheduler.Join(thread);
            process.Release();
            ProcessReaper.WaitIdle();       // its threads' own references too, so its memory is all back
            return exit;
        }

        // A process that never ran. Its capabilities first: one names its thread, which holds a reference on it, and a memory
        // object it holds unmaps itself while the space still exists (#37); then the space, whose own frames go with it.
        private static void Discard(Process process)
        {
            process.CloseAllCapabilities();
            process.Space.Destroy();
            process.Release();
        }

        // Its own process, address space and main thread, with every right, then the grants, in StartInfo's initial handles
        // (#33). A second grant needs a first.
        private static bool GrantInitialCapabilities(Process process, Threading.KernelThread thread, ulong startInfo, Caps.KernelObject grant, Rights rights, ulong badge,
            Caps.KernelObject extra, Rights extraRights)
        {
            var handles = stackalloc ulong[5];
            ulong count = grant == null ? 3UL : extra == null ? 4UL : 5UL;
            if (process.Grant(process, Rights.All, out handles[StartInfo.ProcessHandle]) != Status.Ok
                || process.Grant(process.Space, Rights.All, out handles[StartInfo.AddressSpaceHandle]) != Status.Ok
                || process.Grant(thread, Rights.All, out handles[StartInfo.ThreadHandle]) != Status.Ok
                || (grant != null && Caps.CapabilityTree.Grant(process.Capabilities, grant, rights, badge, out handles[3]) != Status.Ok)
                || (grant != null && extra != null && Caps.CapabilityTree.Grant(process.Capabilities, extra, extraRights, 0, out handles[4]) != Status.Ok))
                return false;

            return process.Space.Fill(startInfo + StartInfo.InitialHandleCountOffset, (byte*)&count, sizeof(ulong))
                && process.Space.Fill(startInfo + StartInfo.InitialHandlesOffset, (byte*)handles, count * sizeof(ulong));
        }

        /// <summary>The ASLR entropy, once at boot: "aslr: image base <a> bits, stack top <b> bits".</summary>
        public static void WriteReport()
        {
            var bits = Aslr.AddressBits(HalMmu.UserLimit);
            KernelLog.Write("aslr: ");
            KernelLog.WriteDecimal((ulong)bits);
            KernelLog.Write("-bit user half, image base ");
            KernelLog.WriteDecimal((ulong)Aslr.ImageEntropyBits(bits));
            KernelLog.Write(" bits, stack top ");
            KernelLog.WriteDecimal((ulong)Aslr.StackEntropyBits(bits));
            KernelLog.WriteLine(" bits of entropy");
        }
    }
}
