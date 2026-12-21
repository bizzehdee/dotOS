using DotKernel.Core.Boot;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// The UART the firmware's console writes to (#55): the device tree's <c>/chosen</c> <c>stdout-path</c>, a path or an
    /// alias, any <c>:options</c> dropped. Its registers are reserved as the kernel's own, so no driver carves the line the
    /// kernel and the firmware (riscv64's SBI console) print on.
    /// </summary>
    internal static unsafe class FirmwareConsole
    {
        private const int MaxPath = 128;

        [KernelAllocates]
        public static void Reserve()
        {
            if (!FirmwareTables.TryOpenDeviceTree(out var tree))
                return;
            if (!tree.TryFindTopLevelNode("chosen", out var chosen) || !tree.TryGetProperty(chosen, "stdout-path", out var value, out var length))
            {
                Debug.KernelLog.WriteLine("firmware console: the device tree names none");
                return;
            }
            var path = stackalloc byte[MaxPath];
            var pathLength = Copy(value, length, path);
            if (pathLength > 0 && path[0] != '/')
            {
                // An alias, named in /aliases.
                var alias = Text(path, 0, pathLength);
                if (!tree.TryFindTopLevelNode("aliases", out var aliases) || !tree.TryGetProperty(aliases, alias, out value, out length))
                    return;
                pathLength = Copy(value, length, path);
            }

            if (!TryResolve(tree, path, pathLength, out var node) || !tree.TryGetProperty(node, "compatible", out var compatible, out var compatibleLength))
            {
                Debug.KernelLog.Write("firmware console: ");
                Debug.KernelLog.WriteAscii(path, pathLength);
                Debug.KernelLog.WriteLine(" was not found");
                return;
            }
            var first = 0;
            while (first < (int)compatibleLength && compatible[first] != 0)
                first++;
            var name = Text(compatible, 0, first);
            for (var i = 0; tree.TryFindCompatible(name, i, out var candidate, out var addressCells, out var sizeCells); i++)
            {
                if (candidate.BodyOffset == node.BodyOffset && tree.TryReadReg(candidate, 0, addressCells, sizeCells, out var address, out var size))
                {
                    HardwareRegistry.ReserveKernelMmio(address, size);
                    Debug.KernelLog.Write("firmware console: reserved ");
                    Debug.KernelLog.WriteHex(address, 8);
                    Debug.KernelLog.WriteLine();
                    return;
                }
            }

            Debug.KernelLog.WriteLine("firmware console: its node has no registers this kernel reads");
        }

        // "/soc/serial@10000000": the first component is a top-level node, each later one a child.
        [KernelAllocates]
        private static bool TryResolve(Hal.DeviceTree.FlattenedDeviceTree tree, byte* path, int length, out Hal.DeviceTree.DeviceTreeNode node)
        {
            node = default;
            var start = 1;
            var found = false;
            for (var i = 1; i <= length; i++)
            {
                if (i < length && path[i] != '/')
                    continue;
                if (i > start)
                {
                    var component = Text(path, start, i - start);
                    // Whole names: a path's components carry their unit address (#144).
                    found = found ? tree.TryFindChild(node, component, exact: true, out node) : tree.TryFindTopLevelNode(component, out node);
                    if (!found)
                        return false;
                }

                start = i + 1;
            }

            return found;
        }

        [KernelAllocates]
        private static string Text(byte* bytes, int start, int length)
        {
            var chars = new char[length];
            for (var i = 0; i < length; i++)
                chars[i] = (char)bytes[start + i];
            return new string(chars);
        }

        // The string up to its NUL or a ':' (options), at most MaxPath bytes.
        private static int Copy(byte* value, uint length, byte* path)
        {
            var count = 0;
            while (count < (int)length && count < MaxPath && value[count] != 0 && value[count] != ':')
            {
                path[count] = value[count];
                count++;
            }

            return count;
        }
    }
}
