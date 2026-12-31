namespace DotOS.Boot.PiShim
{
    /// <summary>What the VideoCore shows, 32 bits for each pixel: as the kernel hands it to a driver.</summary>
    internal struct Framebuffer
    {
        public ulong Address;
        public uint Bytes;
        public uint Width;
        public uint Height;
        public uint Pitch;

        /// <summary>Red is in the lowest byte. Else blue is.</summary>
        public bool IsRedFirst;
    }
}
