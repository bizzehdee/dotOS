using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>The syscalls the tests make, through the runtime's raw stub; and checks that print what failed.</summary>
    internal static unsafe class Kernel
    {
        public static Status Call(SyscallNumber number, out ulong value, ulong a0 = 0, ulong a1 = 0, ulong a2 = 0, ulong a3 = 0, ulong a4 = 0, ulong a5 = 0)
        {
            var registers = stackalloc ulong[7];
            registers[0] = (ulong)number;
            registers[1] = a0;
            registers[2] = a1;
            registers[3] = a2;
            registers[4] = a3;
            registers[5] = a4;
            registers[6] = a5;
            var status = Syscalls.Raw(registers);
            value = registers[1];
            return status;
        }

        /// <summary>Initial handle <paramref name="index"/> from the start information (StartInfo.ProcessHandle and so on).</summary>
        public static ulong InitialHandle(int index) =>
            index < (int)Start.Info->InitialHandleCount ? Start.Info->InitialHandles[index] : 0;

        /// <summary>Prints <paramref name="label"/> followed by <paramref name="value"/> in hexadecimal.</summary>
        public static void PrintHex(string label, ulong value)
        {
            var text = stackalloc byte[128];
            var length = 0;
            for (var i = 0; i < label.Length && length < 100; i++)
                text[length++] = (byte)label[i];
            text[length++] = (byte)' ';
            for (var shift = 60; shift >= 0; shift -= 4)
            {
                var digit = (int)((value >> shift) & 0xF);
                text[length++] = (byte)(digit < 10 ? '0' + digit : 'a' + digit - 10);
            }

            Debug.Print(text, length);
        }

        /// <summary>False, printing <paramref name="what"/>, when <paramref name="condition"/> does not hold.</summary>
        public static bool Check(bool condition, string what)
        {
            if (!condition)
                Debug.Print(what);
            return condition;
        }
    }
}
