using DotKernel.Abi;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// The capabilities this process started with (#33, #48), as its creator put them in its start information: its
    /// process, its address space (0 for a process the runtime's loader made), its main thread, then what its creator
    /// granted, from <see cref="FirstGrant"/>.
    /// </summary>
    public static unsafe class InitialHandles
    {
        public const int Process = StartInfo.ProcessHandle;
        public const int AddressSpace = StartInfo.AddressSpaceHandle;
        public const int Thread = StartInfo.ThreadHandle;

        /// <summary>The first slot a creator's grants fill.</summary>
        public const int FirstGrant = 3;

        /// <summary>How many slots are filled.</summary>
        public static int Count => Start.Info == null ? 0 : (int)Start.Info->InitialHandleCount;

        /// <summary>The handle in slot <paramref name="index"/>; 0 for a slot that is empty or out of range.</summary>
        public static ulong Get(int index) => index >= 0 && index < Count ? Start.Info->InitialHandles[index] : 0;

        /// <summary>
        /// What the creator granted (#59), slot by slot from <see cref="FirstGrant"/>: each capability's type and rights, as
        /// <c>endpoint(send,transfer)</c>, an empty slot as <c>-</c>, separated by spaces; <c>nothing</c> when there are none.
        /// A subsystem logs it at start, so a test can check it holds exactly what Init's list says.
        /// </summary>
        public static string Describe()
        {
            var text = string.Empty;
            for (var i = FirstGrant; i < Count; i++)
            {
                var handle = Get(i);
                var item = handle == 0 || Syscalls.CapInfo(handle, out var info) != Status.Ok
                    ? "-"
                    : TypeName((ObjectType)(info & 0xFF)) + "(" + RightsText((Rights)((info >> 8) & 0xFFFFFF)) + ")";
                text += text.Length == 0 ? item : " " + item;
            }

            return text.Length == 0 ? "nothing" : text;
        }

        private static string TypeName(ObjectType type) => type switch
        {
            ObjectType.Endpoint => "endpoint",
            ObjectType.Notification => "notification",
            ObjectType.MemoryObject => "memory",
            ObjectType.AddressSpace => "address-space",
            ObjectType.Thread => "thread",
            ObjectType.Process => "process",
            ObjectType.IrqHandler => "irq",
            ObjectType.IoPortRange => "ports",
            ObjectType.MmioRegion => "mmio",
            ObjectType.DeviceGrant => "device-grant",
            ObjectType.HardwareRoot => "hardware-root",
            ObjectType.SerialConsole => "serial-console",
            ObjectType.FirmwareRegions => "firmware-regions",
            _ => "kind-" + ((ulong)type).ToString(),
        };

        private static string RightsText(Rights rights)
        {
            var text = string.Empty;
            text = Add(text, rights, Rights.Receive, "receive");
            text = Add(text, rights, Rights.Send, "send");
            text = Add(text, rights, Rights.Signal, "signal");
            text = Add(text, rights, Rights.Wait, "wait");
            text = Add(text, rights, Rights.Read, "read");
            text = Add(text, rights, Rights.Write, "write");
            text = Add(text, rights, Rights.Execute, "execute");
            text = Add(text, rights, Rights.Manage, "manage");
            text = Add(text, rights, Rights.Bind, "bind");
            text = Add(text, rights, Rights.Duplicate, "duplicate");
            text = Add(text, rights, Rights.Transfer, "transfer");
            text = Add(text, rights, Rights.Revoke, "revoke");
            return text;
        }

        private static string Add(string text, Rights rights, Rights right, string name) =>
            (rights & right) == 0 ? text : text.Length == 0 ? name : text + "," + name;
    }
}
