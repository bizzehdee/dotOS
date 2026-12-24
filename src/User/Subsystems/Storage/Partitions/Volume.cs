#nullable enable
namespace DotKernel.StorageSubsystem
{
    /// <summary>A run of a disk's blocks that a filesystem can be on (#71): a partition, or a whole disk without a table.</summary>
    internal sealed class Volume
    {
        public Volume(int number, ulong firstBlock, ulong blocks, string type, string id, string label, bool isReadOnly)
        {
            Number = number;
            FirstBlock = firstBlock;
            Blocks = blocks;
            Type = type;
            Id = id;
            Label = label;
            IsReadOnly = isReadOnly;
        }

        /// <summary>Its number in the table, from 1; 0 for a whole disk.</summary>
        public int Number { get; }

        public ulong FirstBlock { get; }

        public ulong Blocks { get; }

        /// <summary>GPT's type GUID, MBR's type as two digits (<c>0C</c>), or empty for a whole disk.</summary>
        public string Type { get; }

        /// <summary>GPT's unique GUID, or MBR's disk signature and the number (<c>1234ABCD-01</c>); empty when the disk has none.</summary>
        public string Id { get; }

        /// <summary>GPT's name for it, without control characters; whoever made the disk chose it.</summary>
        public string Label { get; }

        public bool IsReadOnly { get; }
    }
}
