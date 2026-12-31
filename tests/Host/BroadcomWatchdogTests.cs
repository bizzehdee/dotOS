using System.Buffers.Binary;
using System.Text;
using DotKernel.Hal.Arm64;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.DeviceTree;
using Xunit;

namespace DotKernel.Hal.Arm64
{
    /// <summary>In place of the kernel's: registers that take a write only with the password, as the chip's do.</summary>
    internal static class Instructions
    {
        public static Dictionary<ulong, uint> Registers { get; } = [];

        public static List<(ulong Offset, uint Value)> Writes { get; } = [];

        public static uint MmioRead32(nuint address) => Registers.GetValueOrDefault((ulong)address & 0xFFF);

        public static void MmioWrite32(nuint address, uint value)
        {
            Assert.Equal(0x5Au, value >> 24);
            Registers[(ulong)address & 0xFFF] = value & 0xFF_FFFF;
            Writes.Add(((ulong)address & 0xFFF, value & 0xFF_FFFF));
        }
    }
}

namespace DotOS.Tests.Host
{
    /// <summary>How the kernel restarts a Raspberry Pi and turns it off (#131): the writes and their order. That they work is for QEMU to say.</summary>
    public sealed unsafe class BroadcomWatchdogTests
    {
        private const ulong Physical = 0x3F10_0000;

        [Fact]
        public void TheWatchdogFiresLastAndTheMarkForOffComesFirst()
        {
            // Without one nothing is touched.
            BroadcomWatchdog.Restart();
            BroadcomWatchdog.PowerOff();
            Assert.Empty(Instructions.Writes);

            var blob = Tree();
            fixed (byte* bytes = blob)
            {
                Assert.True(FlattenedDeviceTree.TryOpen(bytes, (ulong)blob.Length, out var tree));
                var platform = new PlatformAccess(false, default, true, tree, 0, &Map, null);
                BroadcomWatchdog.Initialise(&platform);
            }

            // What the chip has after a start.
            Instructions.Registers[0x1C] = 0x112;
            Instructions.Registers[0x20] = 0x1000;
            BroadcomWatchdog.Restart();
            Assert.Equal([(0x24UL, 10u), (0x1CUL, 0x122u)], Instructions.Writes);

            Instructions.Writes.Clear();
            BroadcomWatchdog.PowerOff();
            Assert.Equal([(0x20UL, 0x1555u), (0x24UL, 10u), (0x1CUL, 0x122u)], Instructions.Writes);
        }

        private static VirtAddr Map(PhysAddr address, ulong bytes)
        {
            Assert.Equal((Physical, 0x28UL), (address.Value, bytes));
            return new VirtAddr(0xFFFF_FFFF_4000_0000);
        }

        // One node under the root, whose cells are one each.
        private static byte[] Tree()
        {
            var names = new List<byte>();
            var structure = new List<byte>();
            void Cell(uint value)
            {
                var cell = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(cell, value);
                structure.AddRange(cell);
            }

            void Padded(IEnumerable<byte> bytes)
            {
                structure.AddRange(bytes);
                while (structure.Count % 4 != 0)
                    structure.Add(0);
            }

            void Property(string name, params byte[] value)
            {
                Cell(3);
                Cell((uint)value.Length);
                Cell((uint)names.Count);
                names.AddRange(Encoding.ASCII.GetBytes(name + "\0"));
                Padded(value);
            }

            Cell(1);
            Padded([0]);
            Property("#address-cells", 0, 0, 0, 1);
            Property("#size-cells", 0, 0, 0, 1);
            Cell(1);
            Padded(Encoding.ASCII.GetBytes("watchdog@3f100000\0"));
            Property("compatible", Encoding.ASCII.GetBytes("brcm,bcm2835-pm\0brcm,bcm2835-pm-wdt\0"));
            Property("reg", 0x3F, 0x10, 0, 0, 0, 0, 1, 0x14);
            Cell(2);
            Cell(2);
            Cell(9);
            const int HeaderBytes = 40, ReservedBytes = 16;
            uint[] header =
            [
                0xD00D_FEED, (uint)(HeaderBytes + ReservedBytes + structure.Count + names.Count), HeaderBytes + ReservedBytes, (uint)(HeaderBytes + ReservedBytes + structure.Count),
                HeaderBytes, 17, 16, 0, (uint)names.Count, (uint)structure.Count,
            ];
            var blob = new byte[HeaderBytes + ReservedBytes];
            for (var i = 0; i < header.Length; i++)
                BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(i * 4), header[i]);
            return [.. blob, .. structure, .. names];
        }
    }
}
