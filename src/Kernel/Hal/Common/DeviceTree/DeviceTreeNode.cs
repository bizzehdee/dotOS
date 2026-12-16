namespace DotKernel.Hal.DeviceTree
{
    // A node found in a FlattenedDeviceTree: where its properties start in the structure block.
    internal readonly struct DeviceTreeNode
    {
        public DeviceTreeNode(uint bodyOffset)
        {
            BodyOffset = bodyOffset;
        }

        public uint BodyOffset { get; }
    }
}
