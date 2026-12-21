using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The requests block in Hal/Common/LimineRequests.S, field for field. Limine writes its answers into
    // it before jumping to _start, and the entry stub passes its address to kmain.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Requests
    {
        public BaseRevisionTag BaseRevision;
        public ExecutableCmdlineRequest ExecutableCmdline;
        public FirmwareTypeRequest FirmwareType;
        public MemoryMapRequest MemoryMap;
        public ExecutableFileRequest ExecutableFile;
        public HhdmRequest Hhdm;
        public DtbRequest Dtb;
        public RiscVBspHartIdRequest RiscVBspHartId;
        public RsdpRequest Rsdp;
        public MpRequest Mp;
        public ModuleRequest Module;
        public FramebufferRequest Framebuffer;
        public DateAtBootRequest DateAtBoot;
    }
}
