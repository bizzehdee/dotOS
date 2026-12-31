using DotKernel.Core.Caps;
using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Boot
{
    /// <summary>
    /// The initrd (#30): the ustar archive limine.conf loads as the module whose string is "initrd". Limine's files live
    /// in boot-loader-reclaimable memory, so the archive is copied into frames the kernel owns before the reclaim, as
    /// the kernel's own file is (.learnings/limine-executable-file-is-reclaimable.md).
    /// </summary>
    internal static unsafe class Initrd
    {
        private const ulong MaxBytes = 64UL * 1024 * 1024;

        private static byte* s_archive;
        private static ulong s_size;

        public static bool Available => s_archive != null;

        /// <summary>Copies the initrd out of boot-loader memory. Before PhysicalMemory.ReclaimBootloaderMemory.</summary>
        public static void Capture(Requests* requests)
        {
            var response = requests->Module.Response;
            if (response == null)
                return;
            for (ulong i = 0; i < response->ModuleCount; i++)
            {
                var module = response->Modules[i];
                if (module == null || !IsInitrd(module->String) || module->Size == 0 || module->Size > MaxBytes)
                    continue;

                var frames = (module->Size + PhysAddr.FrameSize - 1) / PhysAddr.FrameSize;
                var copy = (byte*)PhysicalMemory.Map(PhysicalMemory.AllocateContiguous(frames, 1));
                for (ulong b = 0; b < module->Size; b++)
                    copy[b] = module->Address[b];
                s_archive = copy;
                s_size = module->Size;
                return;
            }
        }

        public static void WriteReport()
        {
            if (!Available)
            {
                KernelLog.WriteLine("initrd: none");
                return;
            }

            KernelLog.Write("initrd: ");
            KernelLog.WriteSize(s_size);
            KernelLog.WriteLine();
        }

        /// <summary>
        /// A copy of the whole archive in a memory object of <paramref name="owner"/>'s, charged to its quota as MemCreate would
        /// charge it (#48): what Init loads programs from. Null when there is no initrd or the memory cannot be had.
        /// </summary>
        [KernelAllocates]
        public static MemoryObject TryCopyFor(Process owner)
        {
            if (!Available)
                return null;
            var pages = (s_size + PhysAddr.FrameSize - 1) / PhysAddr.FrameSize;
            var quota = owner.Quota;
            var charge = Charges.MemoryObject(pages);
            if (pages > MemoryObject.MaxPages || (quota != null && !quota.TryCharge(charge, 0)))
                return null;
            var copy = MemoryObject.TryCreate(owner.Id, owner.Space.HomeNode, pages);
            if (copy == null)
            {
                quota?.Refund(charge, 0);
                return null;
            }

            if (quota != null)
                copy.AttachCharge(quota, charge, 0);
            copy.Write(0, s_archive, s_size);
            return copy;
        }

        /// <summary>The regular file called <paramref name="name"/> in the initrd.</summary>
        public static bool TryFind(string name, out byte* data, out ulong size)
        {
            data = null;
            size = 0;
            return Available && TarArchive.TryFind(s_archive, s_size, name, out data, out size);
        }

        private static bool IsInitrd(byte* text)
        {
            const string expected = "initrd";
            if (text == null)
                return false;
            for (var i = 0; i < expected.Length; i++)
            {
                if (text[i] != expected[i])
                    return false;
            }

            return text[expected.Length] == 0;
        }
    }
}
