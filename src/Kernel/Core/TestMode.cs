namespace DotKernel.Core
{
    // Whether the kernel runs under the integration tests: the command line holds `dk.test-exit`, and
    // the kernel then ends QEMU with a status instead of halting.
    internal static class TestMode
    {
        public const string Token = "dk.test-exit";

        public static bool Enabled { get; set; }
    }
}
