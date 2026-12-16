using DotKernel.Hal.Limine;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// A Limine memory map response in unmanaged memory, as the kernel receives it: a header, an array of
/// entry pointers and the entries.
/// </summary>
internal sealed unsafe class MemoryMapBuilder : IDisposable
{
    private readonly List<(ulong Base, ulong Length, MemoryMapEntryType Type)> _entries = [];
    private NativeBuffer? _buffer;

    public MemoryMapBuilder Add(ulong baseAddress, ulong length, MemoryMapEntryType type)
    {
        _entries.Add((baseAddress, length, type));
        return this;
    }

    /// <summary>Lays the response out; with <paramref name="nullEntry"/>, that entry pointer is null.</summary>
    public MemoryMapResponse* Build(int nullEntry = -1)
    {
        var count = _entries.Count;
        var responseSize = sizeof(MemoryMapResponse);
        var pointersSize = count * sizeof(MemoryMapEntry*);
        _buffer = new NativeBuffer(responseSize + pointersSize + count * sizeof(MemoryMapEntry));
        var response = (MemoryMapResponse*)_buffer.Pointer;
        var pointers = (MemoryMapEntry**)(_buffer.Pointer + responseSize);
        var entries = (MemoryMapEntry*)(_buffer.Pointer + responseSize + pointersSize);
        response->Revision = 0;
        response->EntryCount = (ulong)count;
        response->Entries = pointers;
        for (var i = 0; i < count; i++)
        {
            entries[i] = new MemoryMapEntry { Base = _entries[i].Base, Length = _entries[i].Length, Type = _entries[i].Type };
            pointers[i] = i == nullEntry ? null : &entries[i];
        }

        return response;
    }

    public void Dispose() => _buffer?.Dispose();
}
