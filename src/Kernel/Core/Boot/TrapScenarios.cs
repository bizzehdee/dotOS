using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.Core.Debug;
using DotKernel.Core.Traps;

namespace DotKernel.Core.Boot
{
    // The fp-trap scenario (M4 #22): a trap that returns must hand the interrupted code back every general
    // register, every FP/SIMD register and the FP control register as they were, even though the trap ran
    // C# that clobbered them. The round trip loads patterns, takes a breakpoint and stores what it then
    // finds; the hook clobbers every register a callee may change and does floating-point arithmetic.
    internal static unsafe class TrapScenarios
    {
        private const ulong GprPattern = 0xC0DE_0000_0000_0000;

        private static TrapTestState s_state;
        private static bool s_hookRan;
        private static double s_seed = 1.25;
        private static double s_result;

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_test_trap_roundtrip")]
        private static extern void Roundtrip(TrapTestState* state);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_test_trap_clobber")]
        private static extern void Clobber();

        public static void FpTrap()
        {
            fixed (TrapTestState* state = &s_state)
            {
                for (var i = 0; i < 32; i++)
                    state->GprIn[i] = GprPattern | ((ulong)(i + 1) << 32) | (uint)(0x1111 * (i + 1));
                for (var i = 0; i < 512; i++)
                    state->FpIn[i] = (byte)(i * 7 + 3);

                TrapDispatcher.BreakpointHook = &OnBreakpoint;
                Roundtrip(state);
                TrapDispatcher.BreakpointHook = null;

                if (!s_hookRan)
                    KernelStop.Fail("the breakpoint hook did not run");

                var failures = 0;
                for (var i = 0; i < (int)state->GprCount; i++)
                {
                    if (state->GprOut[i] != state->GprIn[i])
                    {
                        ReportFailure("general register ", (ulong)i, state->GprOut[i]);
                        failures++;
                    }
                }

                for (var i = 0; i < (int)state->FpBytes; i += 8)
                {
                    var expected = *(ulong*)(state->FpIn + i);
                    var actual = *(ulong*)(state->FpOut + i);
                    if (actual != expected)
                    {
                        ReportFailure("FP/SIMD bytes from ", (ulong)i, actual);
                        failures++;
                    }
                }

                if (state->ControlOut != state->ControlIn)
                {
                    ReportFailure("FP control register ", 0, state->ControlOut);
                    failures++;
                }

                if (failures != 0 || state->GprCount == 0 || state->FpBytes == 0)
                    KernelStop.Fail("registers changed across a trap");

                KernelLog.Write("fp-trap: ");
                KernelLog.WriteDecimal(state->GprCount);
                KernelLog.Write(" general registers, ");
                KernelLog.WriteDecimal(state->FpBytes);
                KernelLog.WriteLine(" bytes of FP/SIMD registers and the FP control register preserved across a trap");
            }

            KernelStop.Succeed();
        }

        private static void OnBreakpoint()
        {
            Clobber();
            var value = s_seed;
            for (var i = 0; i < 16; i++)
                value = value * 1.000_001 + i / 3.0;
            s_result = value;
            s_hookRan = true;
        }

        private static void ReportFailure(string what, ulong index, ulong actual)
        {
            KernelLog.Write("trap check failed: ");
            KernelLog.Write(what);
            KernelLog.WriteDecimal(index);
            KernelLog.Write(" reads ");
            KernelLog.WriteHex(actual, 16);
            KernelLog.WriteLine();
        }
    }
}
