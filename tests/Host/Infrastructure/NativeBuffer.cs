using System.Runtime.InteropServices;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// Unmanaged memory at a fixed address, as the kernel's parsers see the image and the stack. The
/// address is known before the contents are written, for data that holds pc-relative pointers.
/// </summary>
public sealed unsafe class NativeBuffer : IDisposable
{
    public NativeBuffer(int size, int alignment = 16)
    {
        Size = size;
        Pointer = (byte*)NativeMemory.AlignedAlloc((nuint)Math.Max(size, 1), (nuint)alignment);
        new Span<byte>(Pointer, size).Clear();
    }

    public byte* Pointer { get; private set; }

    public int Size { get; }

    public ulong Address => (ulong)Pointer;

    public byte* End => Pointer + Size;

    public void Write(byte[] data)
    {
        if (data.Length > Size)
            throw new ArgumentException($"{data.Length} bytes do not fit in {Size}.", nameof(data));
        data.CopyTo(new Span<byte>(Pointer, Size));
    }

    public void WriteU64(int offset, ulong value) => *(ulong*)(Pointer + offset) = value;

    public void Dispose()
    {
        if (Pointer == null)
            return;
        NativeMemory.AlignedFree(Pointer);
        Pointer = null;
    }
}
