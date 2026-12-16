namespace System
{
    // Overlays an array object to reach its first element; mirrors the header fields of Array.
    internal sealed class RawArrayData
    {
#pragma warning disable CS0649
        public uint Length;
        public uint Padding;
        public byte Data;
#pragma warning restore CS0649
    }
}
