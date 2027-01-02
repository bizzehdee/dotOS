using System;
using DotOS.Abi;
using DotKernel.Core.Elf;
using DotKernel.Hal.Contracts;
using DotOS.User.Runtime;

namespace DotOS.Processes
{
    /// <summary>
    /// Loads a static PIE into a new process from user mode (#48), as the kernel's <c>ElfLoader</c> loads Init, with the
    /// same checks (<see cref="ElfImage"/>), layout (<see cref="Aslr"/>, from <c>RandomGet</c>) and start information. The
    /// child's memory is memory objects: each run of a segment's pages with one protection (RELRO pages read-only), its
    /// stack above an unmapped guard page, and its TLS block below that. Each is filled, and relocated, while mapped
    /// read-write in this process's window, then unmapped here and mapped into the child with its final protection, which
    /// hands its frames to the child (P4). Its initial handles are its process, none for its address space (ProcessCreate
    /// gives no Transfer right on it, and a process maps into its own space with 0), its main thread, then the grants.
    /// </summary>
    internal static unsafe class ProgramLoader
    {
        public const ulong StackBytes = 256 * 1024;

        private const ulong PageBytes = PageHeap.PageBytes;
        private const ulong StackPages = StackBytes / PageBytes;
        private const int MachineOffset = 18;

        // Up to three runs per segment (before, inside and after RELRO), the stack and the TLS block.
        private const int MaxObjects = ElfImage.MaxSegments * 3 + 2;

        private const Rights ReadWrite = Rights.Read | Rights.Write;

        public static Status Load(string name, byte* file, ulong length, ProgramOptions options, out ChildProcess child, out string reason)
        {
            child = null;
            reason = null;
            if (!TryArguments(options.Arguments))
            {
                reason = "arguments that are too long or not printable ASCII";
                return Status.InvalidArgument;
            }

            if (!ElfRules.TryForMachine(*(ushort*)(Start.Info->ImageBase + MachineOffset), out var rules))
            {
                reason = ElfLoadErrors.Describe(ElfLoadError.WrongMachine);
                return Status.NotImplemented;
            }

            var error = ElfImage.Parse(file, length, rules, out var image);
            if (error == ElfLoadError.None && options.RequiredSubsystem != null && !RunsUnder(image, options.RequiredSubsystem))
                error = ElfLoadError.WrongSubsystem;
            if (error != ElfLoadError.None)
            {
                reason = ElfLoadErrors.Describe(error);
                return Status.InvalidArgument;
            }

            var build = new Build { Memory = new ulong[MaxObjects] };
            var status = Make(name, file, image, rules, options, ref build, out reason);
            if (status == Status.Ok)
            {
                child = new ChildProcess(name, build.Process, build.Thread, build.Ended, build.Memory, build.MemoryCount, build.LoadAddress, build.LoadAddress + image.Entry,
                    image.SpanEnd, BuildOf(image));
                return Status.Ok;
            }

            Discard(ref build);
            return status;
        }

        /// <summary>
        /// What the logs call a program (#125): its member name's last part, and for a driver package
        /// (<c>drivers/&lt;name&gt;/driver.elf</c>) the package's name; at most 31 characters, any space or control character as '-'.
        /// </summary>
        internal static string DisplayName(string member)
        {
            var name = member ?? string.Empty;
            const string DriverElf = "/driver.elf";
            if (name.EndsWith(DriverElf) && name.Length > DriverElf.Length)
                name = name.Substring(0, name.Length - DriverElf.Length);
            var slash = name.LastIndexOf('/');
            if (slash >= 0)
                name = name.Substring(slash + 1);
            if (name.Length == 0)
                name = "process";
            if (name.Length > 31)
                name = name.Substring(0, 31);
            var chars = new char[name.Length];
            for (var i = 0; i < chars.Length; i++)
                chars[i] = name[i] > 0x20 && name[i] < 0x7F ? name[i] : '-';
            return new string(chars);
        }

        private static Status SetName(ulong process, string name)
        {
            var bytes = stackalloc byte[name.Length];
            for (var i = 0; i < name.Length; i++)
                bytes[i] = (byte)name[i];
            return Syscalls.ProcessSetName(process, bytes, (ulong)name.Length);
        }

        // What the caller had left when a child's quota could not be carved from it, against what the child asked for.
        private static string QuotaShortfall(ProgramOptions options)
        {
            QuotaInfo info;
            if (Syscalls.QuotaGet(InitialHandles.Get(StartInfo.ProcessHandle), &info) != Status.Ok)
                return "its quota could not be carved from this process's";
            return "its quota could not be carved from this process's: it asked for up to " + (options.MemoryBytes >> 20).ToString() + " MiB, "
                + (options.MemoryGuaranteed >> 20).ToString() + " of them set aside, "
                + options.Threads.ToString() + " threads, " + options.Capabilities.ToString() + " capabilities and CPU weight " + options.CpuWeight.ToString()
                + ", and this process has " + (info.MemoryAvailable >> 20).ToString() + " MiB, " + (info.ThreadLimit - info.ThreadsUsed).ToString()
                + " threads, " + (info.CapabilityLimit - info.CapabilitiesUsed).ToString() + " capabilities and CPU weight " + info.CpuWeight.ToString() + " left";
        }

        // Everything but the start: a failure leaves what it made in `build` for Discard.
        private static Status Make(string name, byte* file, in ElfImage image, in ElfRules rules, ProgramOptions options, ref Build build, out string reason)
        {
            reason = "a kernel call failed while building it";
            var bits = (int)Start.Info->AddressBits;
            if (Syscalls.RandomGet(out var imageRandom) != Status.Ok || Syscalls.RandomGet(out var stackRandom) != Status.Ok)
                return Status.NotImplemented;
            var loadBase = Aslr.ImageBase(imageRandom, bits);
            build.LoadAddress = loadBase;
            var stackTop = Aslr.StackTop(stackRandom, bits);
            var stackLow = stackTop - StackBytes;
            if (loadBase + image.SpanEnd > stackLow - 2 * PageBytes)
            {
                reason = ElfLoadErrors.Describe(ElfLoadError.BadLoadAddress);
                return Status.InvalidArgument;
            }

            reason = "a kernel call failed while building it: its end notification";
            var status = Syscalls.NotificationCreate(out build.Ended);
            if (status != Status.Ok)
                return status;
            var quota = new ProcessQuota
            {
                MemoryBytes = options.MemoryBytes,
                Threads = options.Threads,
                Capabilities = options.Capabilities,
                CpuWeight = options.CpuWeight,
                MemoryGuaranteed = options.MemoryGuaranteed,
                MemoryHeadroom = options.MemoryHeadroom,
            };
            var handles = stackalloc ulong[2];
            reason = "a kernel call failed while building it: the process, with its quota";
            status = Syscalls.ProcessCreate(handles, build.Ended, ChildProcess.EndedBit, &quota);
            if (status == Status.QuotaExceeded)
                reason = QuotaShortfall(options);
            if (status != Status.Ok)
                return status;
            build.Process = handles[0];
            var space = handles[1];
            build.Space = space;

            // Its name in the logs and fault reports (#125), before any thread of it exists.
            reason = "a kernel call failed while building it: its name";
            status = SetName(build.Process, DisplayName(name));
            if (status != Status.Ok)
                return status;

            reason = "a kernel call failed while building it: its image";
            status = LoadImage(file, image, loadBase, space, ref build);
            if (status != Status.Ok)
                return status;

            // The stack, its top page holding the start information, and the TLS block below its guard page.
            ulong threadPointer = 0;
            ulong tlsLow = 0;
            ulong tlsPages = 0;
            var tlsLocal = 0UL;
            TlsLayout layout = default;
            if (image.HasTls)
            {
                layout = TlsLayout.Compute(rules.TlsAboveThreadPointer, rules.TlsControlBlockBytes, image.TlsMemoryBytes, image.TlsAlign);
                tlsPages = (layout.BlockBytes + layout.BlockAlign + PageBytes - 1) / PageBytes;
                tlsLow = stackLow - PageBytes - tlsPages * PageBytes;
                var block = (tlsLow + layout.BlockAlign - 1) & ~(layout.BlockAlign - 1);
                threadPointer = block + layout.ThreadPointerOffset;
            }

            var infoAddress = (stackTop - (ulong)sizeof(StartInfo)) & ~15UL;
            reason = "a kernel call failed while building it: its first thread";
            status = Syscalls.ThreadCreate(build.Process, loadBase + image.Entry, infoAddress, infoAddress, threadPointer, out build.Thread);
            if (status != Status.Ok)
                return status;

            reason = "a kernel call failed while building it: its stack or TLS";
            status = CreateLocal(StackPages, ref build, out var stack, out var stackLocal);
            build.StackLocal = stackLocal;
            if (status != Status.Ok)
                return status;
            var tls = -1;
            if (image.HasTls)
            {
                status = CreateLocal(tlsPages, ref build, out tls, out tlsLocal);
                build.TlsLocal = tlsLocal;
                build.TlsPages = tlsPages;
                if (status != Status.Ok)
                    return status;
                var block = (tlsLow + layout.BlockAlign - 1) & ~(layout.BlockAlign - 1);
                Copy((byte*)(tlsLocal + (block + layout.DataOffset - tlsLow)), file + image.TlsFileOffset, image.TlsFileBytes);
                if (!rules.TlsAboveThreadPointer && rules.TlsControlBlockBytes >= sizeof(ulong))
                    *(ulong*)(tlsLocal + (threadPointer - tlsLow)) = threadPointer;      // x64: the control block starts with its own address
            }

            // Its capabilities; from here a failure must revoke what was derived into it (Discard).
            reason = "a kernel call failed while building it: its initial capabilities";
            var info = (StartInfo*)(stackLocal + (infoAddress - stackLow));
            status = Grant(build.Process, build.Process, Rights.All, out info->InitialHandles[StartInfo.ProcessHandle]);
            if (status == Status.Ok)
                status = Grant(build.Process, build.Thread, Rights.All, out info->InitialHandles[StartInfo.ThreadHandle]);
            for (var i = 0; status == Status.Ok && i < options.GrantCount; i++)
            {
                // An empty grant leaves an empty slot (#59): a service the program may not have, in its fixed place.
                if (options.GrantHandle(i) == 0)
                    info->InitialHandles[3 + i] = 0;
                else
                    status = Grant(build.Process, options.GrantHandle(i), options.GrantRights(i), out info->InitialHandles[3 + i]);
            }
            if (status != Status.Ok)
                return status;

            info->Magic = StartInfo.ExpectedMagic;
            info->Version = StartInfo.CurrentVersion;
            info->ImageBase = loadBase + image.SpanStart;
            info->StackLow = stackLow;
            info->StackHigh = stackTop;
            info->ThreadPointer = threadPointer;
            info->AddressBits = (ulong)bits;
            if (Syscalls.RandomGet(out var random0) != Status.Ok || Syscalls.RandomGet(out var random1) != Status.Ok)
                return Status.NotImplemented;
            *(ulong*)info->Random = random0;
            *(ulong*)(info->Random + 8) = random1;
            var arguments = options.Arguments;
            for (var i = 0; i < arguments.Length; i++)
                info->Arguments[i] = (byte)arguments[i];
            info->ArgumentsLength = (ulong)arguments.Length;
            info->InitialHandleCount = (ulong)(3 + options.GrantCount);

            reason = "a kernel call failed while building it: moving its stack and TLS to it";
            status = MoveToChild(ref build, stack, ref build.StackLocal, StackPages, stackLow, space);
            if (status == Status.Ok && tls >= 0)
                status = MoveToChild(ref build, tls, ref build.TlsLocal, tlsPages, tlsLow, space);
            if (status != Status.Ok)
                return status;

            if (options.IsHeld)
            {
                reason = "a kernel call failed while building it: holding its first thread";
                status = Syscalls.ThreadSuspend(build.Thread);
                if (status != Status.Ok)
                    return status;
            }

            status = Syscalls.ThreadStart(build.Thread);
            if (status == Status.Ok)
                reason = null;
            return status;
        }

        // Each segment's runs of pages, filled and relocated in one reserved range here laid out as the image is, then
        // mapped into the child at the load base.
        private static Status LoadImage(byte* file, in ElfImage image, ulong loadBase, ulong space, ref Build build)
        {
            var spanPages = (image.SpanEnd - image.SpanStart) / PageBytes;
            var local = PageHeap.Reserve(spanPages);
            if (local == 0)
                return Status.QuotaExceeded;
            var localBase = local - image.SpanStart;
            var first = build.MemoryCount;
            var status = Status.Ok;
            var relroFirst = image.RelroStart & ~(PageBytes - 1);
            var relroEnd = image.RelroEnd & ~(PageBytes - 1);
            for (var i = 0; status == Status.Ok && i < image.SegmentCount; i++)
            {
                var start = image.SegmentVirtual(i) & ~(PageBytes - 1);
                var end = (image.SegmentVirtual(i) + image.SegmentMemoryBytes(i) + PageBytes - 1) & ~(PageBytes - 1);
                var cutLow = Clamp(relroFirst, start, end);
                var cutHigh = Clamp(relroEnd, cutLow, end);
                status = AddRun(image, i, start, cutLow, false, localBase, ref build);
                if (status == Status.Ok)
                    status = AddRun(image, i, cutLow, cutHigh, true, localBase, ref build);
                if (status == Status.Ok)
                    status = AddRun(image, i, cutHigh, end, false, localBase, ref build);
                if (status == Status.Ok)
                    Copy((byte*)(localBase + image.SegmentVirtual(i)), file + image.SegmentFileOffset(i), image.SegmentFileBytes(i));
            }

            // ElfImage checked every relocation lies, 8-aligned, inside a writable segment.
            for (ulong r = 0; status == Status.Ok && r < image.RelocationCount; r++)
            {
                image.Relocation(r, out var offset, out var addend);
                *(ulong*)(localBase + offset) = loadBase + addend;
            }

            for (var o = first; o < build.MemoryCount; o++)
                Syscalls.MemUnmap(build.Memory[o]);
            PageHeap.Unreserve(local, spanPages);
            for (var o = first; status == Status.Ok && o < build.MemoryCount; o++)
                status = Syscalls.MemMap(build.Memory[o], loadBase + build.RunStart[o], (Rights)build.RunProtectionBits[o], space);
            return status;
        }

        // A run [start, end) of segment i, mapped here read-write at its place in the image's layout.
        private static Status AddRun(in ElfImage image, int i, ulong start, ulong end, bool relro, ulong localBase, ref Build build)
        {
            if (end <= start)
                return Status.Ok;
            var protection = Rights.Read;
            if (image.SegmentExecutable(i))
                protection |= Rights.Execute;
            if (image.SegmentWritable(i) && !relro)
                protection |= Rights.Write;
            var status = Syscalls.MemCreateFor(build.Space, (end - start) / PageBytes, out var memory);
            if (status != Status.Ok)
                return status;
            var index = build.MemoryCount++;
            build.Memory[index] = memory;
            build.RunStart[index] = start;
            build.RunProtectionBits[index] = (ulong)protection;
            return Syscalls.MemMap(memory, localBase + start, ReadWrite);
        }

        // A fresh object of `pages` pages, mapped read-write here in a range of its own.
        private static Status CreateLocal(ulong pages, ref Build build, out int index, out ulong local)
        {
            index = -1;
            local = PageHeap.Reserve(pages);
            if (local == 0)
                return Status.QuotaExceeded;
            var status = Syscalls.MemCreateFor(build.Space, pages, out var memory);
            if (status == Status.Ok)
            {
                index = build.MemoryCount++;
                build.Memory[index] = memory;
                status = Syscalls.MemMap(memory, local, ReadWrite);
            }

            if (status != Status.Ok)
            {
                PageHeap.Unreserve(local, pages);
                local = 0;
            }

            return status;
        }

        // A stack or TLS object, unmapped here, its range given back, and mapped read-write into the child at `address`.
        private static Status MoveToChild(ref Build build, int index, ref ulong local, ulong pages, ulong address, ulong space)
        {
            Syscalls.MemUnmap(build.Memory[index]);
            PageHeap.Unreserve(local, pages);
            local = 0;
            return Syscalls.MemMap(build.Memory[index], address, ReadWrite, space);
        }

        private static Status Grant(ulong process, ulong handle, Rights rights, out ulong granted) =>
            Syscalls.CapGrant(process, handle, rights, out granted);

        // A failed load: the capabilities derived into the child are revoked first, since its own thread's would keep a
        // child that never ran alive for ever; then its memory objects, which unmap themselves, the ranges they were
        // filled in here, and the rest.
        private static void Discard(ref Build build)
        {
            if (build.Thread != 0)
                Syscalls.CapRevoke(build.Thread);
            if (build.Process != 0)
                Syscalls.CapRevoke(build.Process);
            for (var i = 0; i < build.MemoryCount; i++)
                Syscalls.CapClose(build.Memory[i]);
            if (build.StackLocal != 0)
                PageHeap.Unreserve(build.StackLocal, StackPages);
            if (build.TlsLocal != 0)
                PageHeap.Unreserve(build.TlsLocal, build.TlsPages);
            if (build.Thread != 0)
                Syscalls.CapClose(build.Thread);
            if (build.Process != 0)
                Syscalls.CapClose(build.Process);
            if (build.Ended != 0)
                Syscalls.CapClose(build.Ended);
        }

        // Whether the image's subsystem note names `subsystem` (#49).
        private static bool RunsUnder(in ElfImage image, string subsystem) =>
            image.TryFindNote(SubsystemNote.Owner, SubsystemNote.Type, out var name, out var bytes) && ElfImage.TextIs(name, bytes, subsystem);

        private static string BuildOf(in ElfImage image) =>
            image.TryFindNote(ProgramFault.BuildOwner, ProgramFault.BuildType, out var build, out var bytes) && bytes <= ProgramFault.MaxBuildBytes
                ? ProgramFault.Hex(new ReadOnlySpan<byte>(build, (int)bytes)) : string.Empty;

        private static bool TryArguments(string arguments)
        {
            if (arguments == null || arguments.Length > StartInfo.ArgumentsCapacity)
                return false;
            for (var i = 0; i < arguments.Length; i++)
            {
                if (arguments[i] < ' ' || arguments[i] > '~')
                    return false;
            }

            return true;
        }

        private static ulong Clamp(ulong value, ulong low, ulong high) => value < low ? low : value > high ? high : value;

        private static void Copy(byte* target, byte* source, ulong bytes)
        {
            for (ulong i = 0; i < bytes; i++)
                target[i] = source[i];
        }

        // What a load has made so far.
        private struct Build
        {
            public ulong LoadAddress;
            public ulong Process;
            public ulong Space;
            public ulong Thread;
            public ulong Ended;
            public ulong[] Memory;
            public int MemoryCount;
            public fixed ulong RunStart[MaxObjects];
            public fixed ulong RunProtectionBits[MaxObjects];
            public ulong StackLocal;
            public ulong TlsLocal;
            public ulong TlsPages;
        }
    }
}
