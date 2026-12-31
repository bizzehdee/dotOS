using DotKernel.Hal.DeviceTree;
using DotKernel.Hal.Limine;

namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// The answers to the kernel's requests (Limine boot protocol, base revision 6), in memory that the kernel takes back once it has read them. Every
    /// pointer in them is one of the direct map.
    /// </summary>
    internal unsafe struct Answers
    {
        /// <summary>Room for all of them.</summary>
        public const ulong Bytes = 8192;

        private const byte ModelRgb = 1;                            // LIMINE_FRAMEBUFFER_RGB
        private const uint MaxCommandLine = 4096;
        private const ulong CpuInfoBytes = 40;
        private const ulong CpuInfoHardwareId = 8;
        private const ulong CpuResponseBytes = 40;
        private const ulong SupportedRevision = 6;

        private readonly ulong _start;
        private readonly ulong _directMap;
        private ulong _used;

        public Answers(ulong start, ulong directMap)
        {
            _start = start;
            _directMap = directMap;
            _used = 0;
            IsFull = false;
            for (ulong i = 0; i < Bytes / 8; i++)
                ((ulong*)start)[i] = 0;
        }

        /// <summary>There was more to answer than fits: the kernel is not to be started.</summary>
        public bool IsFull { get; private set; }

        public void BaseRevision(Requests* requests)
        {
            requests->BaseRevision.LoadedRevision = SupportedRevision;
            if (requests->BaseRevision.RequestedRevision == SupportedRevision)
                requests->BaseRevision.RequestedRevision = 0;
        }

        public void Hhdm(Requests* requests)
        {
            var response = (HhdmResponse*)Take((ulong)sizeof(HhdmResponse));
            response->Offset = _directMap;
            requests->Hhdm.Response = (HhdmResponse*)Mapped(response);
        }

        public void FirmwareType(Requests* requests)
        {
            var response = (FirmwareTypeResponse*)Take((ulong)sizeof(FirmwareTypeResponse));
            response->FirmwareType = FirmwareKind.RaspberryPi;
            requests->FirmwareType.Response = (FirmwareTypeResponse*)Mapped(response);
        }

        public void DeviceTree(Requests* requests, byte* blob)
        {
            var response = (DtbResponse*)Take((ulong)sizeof(DtbResponse));
            response->Blob = (byte*)Mapped(blob);
            requests->Dtb.Response = (DtbResponse*)Mapped(response);
        }

        /// <summary>The firmware's, where the device tree has it. It is not copied: it ends with a 0 there.</summary>
        public void CommandLine(Requests* requests, FlattenedDeviceTree tree)
        {
            if (!TryGetCommandLine(tree, out var text, out _))
                return;
            var response = (ExecutableCmdlineResponse*)Take((ulong)sizeof(ExecutableCmdlineResponse));
            response->Cmdline = (byte*)Mapped(text);
            requests->ExecutableCmdline.Response = (ExecutableCmdlineResponse*)Mapped(response);
        }

        private static bool TryGetCommandLine(FlattenedDeviceTree tree, out byte* text, out uint length)
        {
            text = null;
            length = 0;
            return tree.TryFindTopLevelNode("chosen", out var chosen) && tree.TryGetProperty(chosen, "bootargs", out text, out length)
                && length != 0 && length <= MaxCommandLine && text[length - 1] == 0;
        }

        /// <summary>Limine says here which partition the kernel is from. That is where the kernel looks for the system.</summary>
        public void Kernel(Requests* requests, FlattenedDeviceTree tree, byte* file, ulong bytes)
        {
            var response = (ExecutableFileResponse*)Take((ulong)sizeof(ExecutableFileResponse));
            var kernel = File((ulong)file, bytes, "kernel.elf", "");
            if (TryGetCommandLine(tree, out var text, out var length))
                SystemVolume.TryRead(text, length, kernel->GptPartitionUuid);
            response->ExecutableFile = (LimineFile*)Mapped(kernel);
            requests->ExecutableFile.Response = (ExecutableFileResponse*)Mapped(response);
        }

        public void Initrd(Requests* requests, ulong start, ulong bytes)
        {
            var response = (ModuleResponse*)Take((ulong)sizeof(ModuleResponse));
            var modules = (LimineFile**)Take((ulong)sizeof(LimineFile*));
            modules[0] = (LimineFile*)Mapped(File(start, bytes, "initrd.tar", "initrd"));
            response->ModuleCount = 1;
            response->Modules = (LimineFile**)Mapped(modules);
            requests->Module.Response = (ModuleResponse*)Mapped(response);
        }

        public void Framebuffer(Requests* requests, PiShim.Framebuffer from)
        {
            var response = (FramebufferResponse*)Take((ulong)sizeof(FramebufferResponse));
            var list = (LimineFramebuffer**)Take((ulong)sizeof(LimineFramebuffer*));
            // Longer than what the kernel reads of it: the protocol has more fields, all 0.
            var framebuffer = (LimineFramebuffer*)Take(128);
            framebuffer->Address = from.Address + _directMap;
            framebuffer->Width = from.Width;
            framebuffer->Height = from.Height;
            framebuffer->Pitch = from.Pitch;
            framebuffer->BitsPerPixel = 32;
            framebuffer->MemoryModel = ModelRgb;
            framebuffer->RedMaskSize = framebuffer->GreenMaskSize = framebuffer->BlueMaskSize = 8;
            framebuffer->RedMaskShift = (byte)(from.IsRedFirst ? 0 : 16);
            framebuffer->GreenMaskShift = 8;
            framebuffer->BlueMaskShift = (byte)(from.IsRedFirst ? 16 : 0);
            list[0] = (LimineFramebuffer*)Mapped(framebuffer);
            response->FramebufferCount = 1;
            response->Framebuffers = (LimineFramebuffer**)Mapped(list);
            requests->Framebuffer.Response = (FramebufferResponse*)Mapped(response);
        }

        /// <summary>A limine_mp_info for the CPU with this MPIDR; its physical address.</summary>
        public ulong NewCpu(ulong id)
        {
            var info = Take(CpuInfoBytes);
            *(ulong*)(info + CpuInfoHardwareId) = id;
            return (ulong)info;
        }

        public void Cpus(Requests* requests, in CpuList cpus, ulong bootId)
        {
            // limine_mp_response for aarch64: revision, flags, bsp_mpidr, cpu_count, cpus.
            var response = (ulong*)Take(CpuResponseBytes);
            var list = (ulong*)Take((ulong)cpus.Count * 8);
            for (var i = 0; i < cpus.Count; i++)
                list[i] = cpus.Info(i) + _directMap;
            response[2] = bootId & CpuList.AffinityMask;
            response[3] = (ulong)cpus.Count;
            response[4] = (ulong)Mapped(list);
            requests->Mp.Response = (byte*)Mapped(response);
        }

        /// <summary>Last of all: nothing may be allocated after it.</summary>
        public void MemoryMap(Requests* requests, in MemoryLayout memory)
        {
            var response = (MemoryMapResponse*)Take((ulong)sizeof(MemoryMapResponse));
            var list = (MemoryMapEntry**)Take((ulong)memory.Count * 8);
            var entries = (MemoryMapEntry*)Take((ulong)(memory.Count * sizeof(MemoryMapEntry)));
            if (IsFull)
                return;
            for (var i = 0; i < memory.Count; i++)
            {
                entries[i] = memory[i];
                list[i] = (MemoryMapEntry*)Mapped(entries + i);
            }

            response->EntryCount = (ulong)memory.Count;
            response->Entries = (MemoryMapEntry**)Mapped(list);
            requests->MemoryMap.Response = (MemoryMapResponse*)Mapped(response);
        }

        private LimineFile* File(ulong start, ulong bytes, string path, string text)
        {
            var file = (LimineFile*)Take((ulong)sizeof(LimineFile));
            file->Address = (byte*)(start + _directMap);
            file->Size = bytes;
            file->Path = Text(path);
            file->String = Text(text);
            return file;
        }

        private byte* Text(string text)
        {
            var copy = Take((ulong)text.Length + 1);
            for (var i = 0; i < text.Length; i++)
                copy[i] = (byte)text[i];
            return (byte*)Mapped(copy);
        }

        private readonly void* Mapped(void* physical) => (byte*)physical + _directMap;

        // Once it is full, what comes after goes over what there is: the kernel does not get to see it.
        private byte* Take(ulong bytes)
        {
            bytes = (bytes + 15) & ~15UL;
            if (bytes > Bytes - _used)
            {
                IsFull = true;
                _used = 0;
            }

            var taken = (byte*)(_start + _used);
            _used += bytes;
            return taken;
        }
    }
}
