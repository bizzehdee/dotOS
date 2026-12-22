using DotKernel.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Debug;
using DotKernel.Core.Interrupts;
using DotKernel.Core.Ipc;
using DotKernel.Core.Sync;
using DotKernel.Core.Threading;
using DotKernel.Core.Time;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// The serial port the kernel logs to, offered to user mode as an object (#149): SerialRead (84) and SerialWrite (85) let
    /// its holder, the Console subsystem, type and print on the line the kernel keeps. Carved from the hardware root once;
    /// until then the port's receive interrupt is off. What is written does not enter the kernel's log.
    /// </summary>
    internal sealed unsafe class SerialConsole : KernelObject
    {
        /// <summary>The most bytes one call moves.</summary>
        public const ulong MaxTransfer = 512;

        private const int RingBytes = 1024;
        private const ulong ReceivedBit = 1;
        private const ulong MaxTimeout = 1UL << 62;

        private static SpinLock s_lock;
        private static bool s_carved;
        private static byte[] s_ring;
        private static int s_head;
        private static int s_count;
        private static Notification s_received;

        [KernelAllocates]
        private SerialConsole()
        {
        }

        public override ObjectType Type => ObjectType.SerialConsole;

        /// <summary>The port, with its receive interrupt on; null once it has been carved.</summary>
        [KernelAllocates]
        public static SerialConsole TryCarve()
        {
            var state = SpinLock.Acquire(ref s_lock);
            var first = !s_carved;
            s_carved = true;
            SpinLock.Release(ref s_lock, state);
            if (!first)
                return null;

            var console = new SerialConsole();
            s_ring = new byte[RingBytes];
            s_received = new Notification();
            console.AddReference();         // the kernel's, for ever: the interrupt handler stays
            if (!InterruptStartup.Available || !InterruptStartup.TryStartSerialReceive(out var line) || !InterruptDispatcher.TryRegister(line, &OnReceive))
                KernelLog.WriteLine("serial console: no receive interrupt; it can only be written to");
            else
                Drain();                    // a byte that came before the line was routed holds an edge-triggered line up
            return console;
        }

        /// <summary>
        /// SerialRead(console, buffer, length, timeout): the bytes received, at most <paramref name="length"/>, waiting for the
        /// first at most <paramref name="timeout"/> nanoseconds (0: for ever), then <see cref="Status.TimedOut"/>.
        /// </summary>
        public static Status Read(KernelThread self, ulong handle, ulong buffer, ulong length, ulong timeout, out ulong count)
        {
            count = 0;
            if (length == 0 || length > MaxTransfer)
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.SerialConsole, Rights.Read, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            target.Release();               // the kernel's own reference keeps it

            var bytes = stackalloc byte[(int)MaxTransfer];
            var deadline = timeout == 0 ? 0 : (long)Clock.Nanoseconds + (long)(timeout < MaxTimeout ? timeout : MaxTimeout);
            while (true)
            {
                count = Take(bytes, length);
                if (count != 0)
                {
                    status = self.Space.CopyOut(bytes, buffer, count);
                    if (status != Status.Ok)
                        count = 0;
                    return status;
                }

                status = s_received.Wait(self, block: true, deadline, out _);
                if (status != Status.Ok)
                    return status;
            }
        }

        /// <summary>SerialWrite(console, buffer, length): the bytes, unchanged, on the line.</summary>
        public static Status Write(KernelThread self, ulong handle, ulong buffer, ulong length)
        {
            if (length > MaxTransfer)
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.SerialConsole, Rights.Write, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            target.Release();
            var bytes = stackalloc byte[(int)MaxTransfer];
            status = self.Space.CopyIn(buffer, bytes, length);
            if (status == Status.Ok)
                KernelLog.WriteRaw(bytes, (int)length);
            return status;
        }

        protected override void Unreferenced()
        {
            // Never: the kernel's own reference keeps it.
        }

        private static ulong Take(byte* bytes, ulong length)
        {
            var state = SpinLock.Acquire(ref s_lock);
            ulong taken = 0;
            while (taken < length && s_count > 0)
            {
                bytes[taken++] = s_ring[s_head];
                s_head = (s_head + 1) % RingBytes;
                s_count--;
            }

            SpinLock.Release(ref s_lock, state);
            return taken;
        }

        private static void OnReceive(uint number) => Drain();

        // Everything the UART holds, which drops its interrupt; what the ring has no room for is lost.
        private static void Drain()
        {
            var state = SpinLock.Acquire(ref s_lock);
            var any = false;
            while (HalPlatform.TryReadSerial(out var value))
            {
                any = true;
                if (s_count == RingBytes)
                    continue;
                s_ring[(s_head + s_count) % RingBytes] = value;
                s_count++;
            }

            SpinLock.Release(ref s_lock, state);
            if (any)
                s_received.Signal(ReceivedBit);
        }
    }
}
