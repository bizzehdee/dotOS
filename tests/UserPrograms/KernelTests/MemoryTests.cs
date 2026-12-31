using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Tests.KernelTests
{
    /// <summary>
    /// Move-only memory objects (#37), between two copies of this program sharing the endpoint the kernel granted as initial
    /// handle 3. The sender fills an object and sends it; it then cannot reach it any more; the receiver finds the pattern;
    /// fresh objects are all zero.
    /// </summary>
    internal static unsafe class MemoryTests
    {
        private const int Shared = 3;
        private const ulong Pages = 4;
        private const ulong PageBytes = 4096;
        private const ulong ReadWrite = (ulong)(Rights.Read | Rights.Write);

        public static int Sender()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer) == Status.Ok, "mem-sender: IpcBufferSet failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out _, 0) == Status.InvalidArgument, "mem-sender: MemCreate(0) was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out _, 65_537) == Status.InvalidArgument, "mem-sender: an oversized MemCreate was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var memory, Pages) == Status.Ok, "mem-sender: MemCreate failed");
            // #48: CapInfo gives a memory object's size in pages in bits 32-63, beside its type and rights.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapInfo, out var info, memory) == Status.Ok && info >> 32 == Pages
                && (ObjectType)(info & 0xFF) == ObjectType.MemoryObject && (Rights)((info >> 8) & 0xFF_FFFF) == (Rights.Read | Rights.Write | Rights.Execute | Rights.Transfer | Rights.Revoke),
                "mem-sender: CapInfo did not give the memory object's size, type and rights");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.RandomGet, out var first) == Status.Ok && Kernel.Call(SyscallNumber.RandomGet, out var second) == Status.Ok
                && first != second, "mem-sender: RandomGet failed or repeated itself");
            // Refused twice over: its capability has no Duplicate right, and the tree refuses move-only objects anyway.
            var duplicate = Kernel.Call(SyscallNumber.CapDuplicate, out _, memory, (ulong)Rights.All);
            ok &= Kernel.Check(duplicate is Status.MissingRights or Status.WrongType, "mem-sender: a memory object was duplicated");

            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, memory, 0x0000_0000_2000_0800, ReadWrite) == Status.InvalidAddress, "mem-sender: a misaligned map was accepted");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, memory, 0x0000_0000_2000_0000, (ulong)(Rights.Read | Rights.Write | Rights.Execute)) == Status.InvalidArgument,
                "mem-sender: a writable and executable map was accepted");
            var address = MapSomewhere(memory, ReadWrite);
            ok &= Kernel.Check(address != 0, "mem-sender: MemMap failed everywhere");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, memory, address + 0x100_0000, ReadWrite) == Status.InvalidArgument, "mem-sender: a second map was accepted");

            // The last page of the user half (#239), and one that runs into this one half-way (#240), which stays as it was.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemCreate, out var other, 2) == Status.Ok, "mem-sender: a second MemCreate failed");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, other, (1UL << (int)Start.Info->AddressBits) - 2 * PageBytes, ReadWrite) == Status.InvalidAddress,
                "mem-sender: the last page could be mapped");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, other, address - PageBytes, ReadWrite) == Status.InvalidAddress, "mem-sender: two objects at one address");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.DebugPrint, out _, address - PageBytes, 8) == Status.InvalidAddress, "mem-sender: a refused map left a page behind");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemMap, out _, other, address - 2 * PageBytes, ReadWrite) == Status.Ok, "mem-sender: no map after a refused one");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, other) == Status.Ok, "mem-sender: CapClose failed");

            var words = (ulong*)address;
            for (ulong i = 0; i < Pages * PageBytes / 8; i++)
                words[i] = 0xC0DE_0000_0000_0000 | i;
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.MemProtect, out _, memory, (ulong)Rights.Read) == Status.Ok, "mem-sender: MemProtect failed");

            buffer[IpcBuffer.CapabilitiesOffset / 8] = memory;
            var status = Ipc.Call(endpoint, MessageInfo.Make(7, 0, 1), 0, 0, 0, 0, out var reply);
            ok &= Kernel.Check(status == Status.Ok && reply.Words[0] == 1, "mem-sender: the receiver did not find the pattern");

            // Gone from here: the handle and the mapping.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapInfo, out _, memory) == Status.InvalidHandle, "mem-sender: the handle survived the transfer");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.DebugPrint, out _, address, 8) == Status.InvalidAddress, "mem-sender: the old mapping is still reachable");

            status = Ipc.Call(endpoint, MessageInfo.Make(9, 0, 0), 0, 0, 0, 0, out reply);
            ok &= Kernel.Check(status == Status.Ok && reply.Words[0] == 1, "mem-sender: the receiver found a fresh page that was not zero");
            Debug.Print(ok ? "memory: sized by CapInfo, moved with its contents, gone from the sender, fresh pages zero" : "memory: failed");
            return ok ? 0 : 1;
        }

        public static int Receiver()
        {
            var endpoint = Kernel.InitialHandle(Shared);
            var buffer = stackalloc ulong[IpcBuffer.Bytes / 8];
            var ok = Kernel.Check(Kernel.Call(SyscallNumber.IpcBufferSet, out _, (ulong)buffer) == Status.Ok, "mem-receiver: IpcBufferSet failed");

            var status = Ipc.Receive(endpoint, out var message);
            var memory = buffer[IpcBuffer.CapabilitiesOffset / 8];
            ulong intact = 0;
            var address = status == Status.Ok && MessageInfo.Capabilities(message.Info) == 1 ? MapSomewhere(memory, (ulong)Rights.Read) : 0;
            if (address != 0)
            {
                intact = 1;
                var words = (ulong*)address;
                for (ulong i = 0; i < Pages * PageBytes / 8; i++)
                    intact &= words[i] == (0xC0DE_0000_0000_0000 | i) ? 1UL : 0;
            }

            // Freed, and then fresh objects (which may reuse its frames) all zero.
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, memory) == Status.Ok, "mem-receiver: closing the object failed");
            status = Ipc.ReplyReceive(endpoint, MessageInfo.Make(7, 1, 0), intact, 0, 0, 0, out message);
            ulong zero = 1;
            for (var round = 0; round < 4 && status == Status.Ok; round++)
            {
                if (Kernel.Call(SyscallNumber.MemCreate, out var fresh, Pages * 4) != Status.Ok)
                {
                    zero = 0;
                    break;
                }

                var at = MapSomewhere(fresh, (ulong)Rights.Read);
                var words = (ulong*)at;
                for (ulong i = 0; at != 0 && i < Pages * 4 * PageBytes / 8; i++)
                    zero &= words[i] == 0 ? 1UL : 0;
                zero &= at != 0 ? 1UL : 0;
                Kernel.Call(SyscallNumber.CapClose, out _, fresh);
            }

            ok &= Kernel.Check(status == Status.Ok && MessageInfo.Label(message.Info) == 9, "mem-receiver: the last message did not come");
            Ipc.Reply(MessageInfo.Make(9, 1, 0), zero, 0, 0, 0);
            return ok ? 0 : 1;
        }

        // The first of a few addresses where the object fits (ASLR may have put an image under one).
        private static ulong MapSomewhere(ulong memory, ulong protection)
        {
            for (ulong candidate = 0x0000_0000_2000_0000; candidate < 0x0000_0000_4000_0000; candidate += 0x0400_0000)
            {
                if (Kernel.Call(SyscallNumber.MemMap, out _, memory, candidate, protection) == Status.Ok)
                    return candidate;
            }

            return 0;
        }
    }
}
