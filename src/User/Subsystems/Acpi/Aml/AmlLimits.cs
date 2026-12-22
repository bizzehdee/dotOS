#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>What one evaluation may use (#62), so that no bytecode can hang the subsystem or overflow its stack.</summary>
    internal static class AmlLimits
    {
        /// <summary>Methods active at once (ACPICA stops at 255 too).</summary>
        public const int CallDepth = 255;

        /// <summary>Terms inside terms, over every active method; <see cref="StackBytes"/> is sized for it.</summary>
        public const int Nesting = 2048;

        /// <summary>The stack an evaluating thread needs.</summary>
        public const ulong StackBytes = 4 * 1024 * 1024;

        public const int BufferBytes = 1024 * 1024;

        public const int PackageElements = 64 * 1024;

        /// <summary>What one copy may take, a package's elements counting <see cref="ElementBytes"/> each.</summary>
        public const int CopyBytes = 4 * 1024 * 1024;

        public const int ElementBytes = 16;

        /// <summary>How deep packages may hold packages, where they are walked.</summary>
        public const int PackageDepth = 256;

        public const ulong LoopNanoseconds = 30_000_000_000;

        public const ulong EvaluationNanoseconds = 60_000_000_000;

        /// <summary>The longest one <c>Sleep</c> waits, as ACPICA.</summary>
        public const ulong SleepMilliseconds = 2000;

        public const ulong StallMicroseconds = 255;
    }
}
