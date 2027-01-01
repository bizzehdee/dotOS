#nullable enable
using System.Collections.Generic;

namespace DotOS.DebugSubsystem
{
    /// <summary>
    /// The registers GDB is told an architecture has (#61), in its order: each one's size and which word of a
    /// <c>ThreadRegisters</c> holds it, if any. GDB refuses an x64 description without the x87 registers; the
    /// kernel gives neither those nor the SSE ones, so they are reported as unavailable. The names are GDB's (its manual, "Standard Target
    /// Features").
    /// </summary>
    internal sealed class RegisterLayout
    {
        // The words after the 32 general registers.
        private const int ProgramCounter = 32;
        private const int StackPointer = 33;
        private const int Flags = 34;
        private const int ThreadPointer = 35;
        private const int None = -1;

        private readonly List<Register> _registers = new List<Register>();
        private readonly List<string> _lines = new List<string>();

        private RegisterLayout(string architecture)
        {
            _lines.Add("<?xml version=\"1.0\"?><!DOCTYPE target SYSTEM \"gdb-target.dtd\"><target version=\"1.0\"><architecture>" + architecture + "</architecture>");
        }

        public int Count => _registers.Count;

        public Register this[int index] => _registers[index];

        /// <summary>The target description GDB reads.</summary>
        public string Description { get; private set; } = string.Empty;

        /// <summary>For <c>Platform.Architecture</c>: x64, arm64 or riscv64.</summary>
        public static RegisterLayout For(string architecture)
        {
            var layout = architecture == "x64" ? X64() : architecture == "arm64" ? Arm64() : RiscV64();
            layout._lines.Add("</target>");
            layout.Description = string.Concat(layout._lines.ToArray());
            return layout;
        }

        private static RegisterLayout X64()
        {
            var layout = new RegisterLayout("i386:x86-64");
            layout.Begin("org.gnu.gdb.i386.core");
            // GDB's order; ThreadRegisters numbers them as DWARF does: rax, rdx, rcx, rbx, rsi, rdi, rbp.
            layout.Add("rax", 64, 0);
            layout.Add("rbx", 64, 3);
            layout.Add("rcx", 64, 2);
            layout.Add("rdx", 64, 1);
            layout.Add("rsi", 64, 4);
            layout.Add("rdi", 64, 5);
            layout.Add("rbp", 64, 6, "data_ptr");
            layout.Add("rsp", 64, StackPointer, "data_ptr");
            for (var i = 8; i < 16; i++)
                layout.Add("r" + i, 64, i);
            layout.Add("rip", 64, ProgramCounter, "code_ptr");
            layout.Add("eflags", 32, Flags);
            layout.AddAll("cs ss ds es fs gs", 32);
            for (var i = 0; i < 8; i++)
                layout.Add("st" + i, 80, None, "i387_ext");
            layout.AddAll("fctrl fstat ftag fiseg fioff foseg fooff fop", 32);
            layout.End();
            layout.Begin("org.gnu.gdb.i386.sse");
            for (var i = 0; i < 16; i++)
                layout.Add("xmm" + i, 128, None, "uint128");
            layout.Add("mxcsr", 32, None);
            layout.End();
            layout.Begin("org.gnu.gdb.i386.segments");
            layout.Add("fs_base", 64, ThreadPointer);
            layout.Add("gs_base", 64, None);
            layout.End();
            return layout;
        }

        private static RegisterLayout Arm64()
        {
            var layout = new RegisterLayout("aarch64");
            layout.Begin("org.gnu.gdb.aarch64.core");
            for (var i = 0; i <= 30; i++)
                layout.Add("x" + i, 64, i);
            layout.Add("sp", 64, StackPointer, "data_ptr");
            layout.Add("pc", 64, ProgramCounter, "code_ptr");
            layout.Add("cpsr", 32, Flags);
            layout.End();
            return layout;
        }

        private static RegisterLayout RiscV64()
        {
            var layout = new RegisterLayout("riscv:rv64");
            layout.Begin("org.gnu.gdb.riscv.cpu");
            for (var i = 0; i < 32; i++)
                layout.Add("x" + i, 64, i == 2 ? StackPointer : i);
            layout.Add("pc", 64, ProgramCounter, "code_ptr");
            layout.End();
            // Not given, but without them GDB refuses a program that was built to use them (#189).
            layout.Begin("org.gnu.gdb.riscv.fpu");
            for (var i = 0; i < 32; i++)
                layout.Add("f" + i, 64, None, "ieee_double");
            layout.AddAll("fflags frm fcsr", 32);
            layout.End();
            return layout;
        }

        private void Begin(string feature) => _lines.Add("<feature name=\"" + feature + "\">");

        private void End() => _lines.Add("</feature>");

        private void Add(string name, int bits, int word, string? type = null)
        {
            _registers.Add(new Register(bits, word));
            _lines.Add("<reg name=\"" + name + "\" bitsize=\"" + bits + "\"" + (type == null ? "" : " type=\"" + type + "\"") + "/>");
        }

        // Several of one size that the kernel does not give.
        private void AddAll(string names, int bits)
        {
            var start = 0;
            for (var i = 0; i <= names.Length; i++)
            {
                if (i != names.Length && names[i] != ' ')
                    continue;
                Add(names.Substring(start, i - start), bits, None);
                start = i + 1;
            }
        }

        internal readonly struct Register
        {
            public Register(int bits, int word)
            {
                Bits = bits;
                Word = word;
            }

            public int Bits { get; }

            /// <summary>Its word in a <c>ThreadRegisters</c>; -1 when the kernel does not give it.</summary>
            public int Word { get; }
        }
    }
}
