using System.Buffers.Binary;

namespace DotOS.CortexA53;

/// <summary>
/// Keeps two faults of the Cortex-A53, up to revision r0p4 (the Raspberry Pi 3 and Zero 2 W), out of a linked arm64 image (#244). The .NET compiler knows
/// neither, and linkers cannot tell its code from data.
/// <list type="bullet">
/// <item>835769: a 64-bit multiply-accumulate right after a load, a store or a prefetch can give a wrong result.</item>
/// <item>843419: an <c>ADRP</c> in the last two words of a page, then a load or a store, and then at once or one instruction later a load or store by
/// the register of the <c>ADRP</c>, can use a wrong address. The one instruction between may not be a branch.</item>
/// </list>
/// The last instruction of either moves to a place of its own, and a branch there and one back go between. It does not matter to these instructions where they
/// are. The image brings the room for it: from <see cref="RoomStart"/> to <see cref="RoomEnd"/>.
/// </summary>
public static class CortexA53Errata
{
    public const string RoomStart = "dk_a53_veneers";
    public const string RoomEnd = "dk_a53_veneers_end";

    private const int VeneerBytes = 8;
    private const uint Branch = 0x1400_0000;
    private const uint BranchOffsetMask = 0x03FF_FFFF;
    private const long BranchReach = 1L << 27;

    /// <summary>One place in the code, by address, and which instruction of the sequence has to move.</summary>
    public readonly record struct Place(int Erratum, ulong Address);

    /// <summary>All such places in the image's code.</summary>
    public static IReadOnlyList<Place> Find(ReadOnlySpan<byte> image)
    {
        var places = new List<Place>();
        foreach (var range in ElfFile.Code(image))
            Find(image.Slice(range.Offset, range.Bytes), range.Address, places);
        return places;
    }

    /// <summary>Changes the image so that <see cref="Find"/> finds none; how many places it changed.</summary>
    public static int Fix(Span<byte> image)
    {
        var room = ElfFile.Symbol(image, RoomStart);
        var end = ElfFile.Symbol(image, RoomEnd);
        var count = 0;
        foreach (var place in Find(image))
        {
            var veneer = room + (ulong)(count * VeneerBytes);
            if (veneer + VeneerBytes > end)
                throw new InvalidDataException($"no room for more than {count} veneers between {RoomStart} and {RoomEnd}");
            var from = image[ElfFile.FileOffset(image, place.Address)..];
            var to = image[ElfFile.FileOffset(image, veneer)..];
            BinaryPrimitives.WriteUInt32LittleEndian(to, BinaryPrimitives.ReadUInt32LittleEndian(from));
            BinaryPrimitives.WriteUInt32LittleEndian(to[4..], BranchTo(veneer + 4, place.Address + 4));
            BinaryPrimitives.WriteUInt32LittleEndian(from, BranchTo(place.Address, veneer));
            count++;
        }

        return Find(image).Count == 0 ? count : throw new InvalidDataException("a sequence is left");
    }

    private static uint BranchTo(ulong from, ulong to)
    {
        var distance = (long)(to - from);
        if (distance is < -BranchReach or >= BranchReach)
            throw new InvalidDataException("a veneer is out of a branch's reach");
        return Branch | ((uint)(distance >> 2) & BranchOffsetMask);
    }

    private static void Find(ReadOnlySpan<byte> code, ulong address, List<Place> places)
    {
        for (var at = 0; at + 8 <= code.Length; at += 4)
        {
            var first = Word(code, at);
            if (IsMemoryAccess(first) && IsMultiplyAccumulate(Word(code, at + 4)))
                places.Add(new Place(835769, address + (ulong)at + 4));

            if (!IsAdrp(first) || ((address + (ulong)at) & 0xFFF) is not (0xFF8 or 0xFFC) || at + 12 > code.Length || !IsMemoryAccess(Word(code, at + 4)))
                continue;
            var register = first & 0x1F;
            if (IsAccessBy(Word(code, at + 8), register))
                places.Add(new Place(843419, address + (ulong)at + 8));
            else if (at + 16 <= code.Length && !IsBranch(Word(code, at + 8)) && IsAccessBy(Word(code, at + 12), register))
                places.Add(new Place(843419, address + (ulong)at + 12));
        }
    }

    private static uint Word(ReadOnlySpan<byte> code, int at) => BinaryPrimitives.ReadUInt32LittleEndian(code[at..]);

    // Arm ARM C4.1: loads and stores have bit 27 set and bit 25 clear.
    private static bool IsMemoryAccess(uint word) => (word & 0x0A00_0000) == 0x0800_0000;

    // B (C4.1.93). One between the two accesses keeps the fault away, as what this tool puts there does.
    private static bool IsBranch(uint word) => (word & 0xFC00_0000) == Branch;

    private static bool IsAdrp(uint word) => (word & 0x9F00_0000) == 0x9000_0000;

    // A load or store with an unsigned offset (C4.1.94), whose base is this register.
    private static bool IsAccessBy(uint word, uint register) => (word & 0x3B00_0000) == 0x3900_0000 && ((word >> 5) & 0x1F) == register;

    // MADD, MSUB, SMADDL, SMSUBL, UMADDL and UMSUBL, 64 bits, with something to add to: with XZR it is a multiplication, which is safe. As LLVM does, this
    // makes no exception for one that has to wait for what was loaded.
    private static bool IsMultiplyAccumulate(uint word) =>
        (word & 0xFF00_0000) == 0x9B00_0000 && ((word >> 21) & 7) is (0 or 1 or 5) && ((word >> 10) & 0x1F) != 0x1F;
}
