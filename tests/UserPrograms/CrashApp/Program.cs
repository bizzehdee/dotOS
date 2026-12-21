using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.CrashApp
{
    /// <summary>
    /// An app that crashes as soon as it starts (#58), for the supervision scenario: built as <c>crash-app</c>, whose
    /// manifest asks ApiNative to restart it after a crash, and as <c>crash-app-plain</c>, without a manifest.
    /// </summary>
    public static class Program
    {
        private static Holder s_nothing = null;

        public static int Main()
        {
            Debug.Print("crash-app: starting, and crashing on purpose");
            // Its last line in Log too (#60), so its supervisor's crash report can quote it.
            if (NativeApi.Log(out var log) == Status.Ok)
                log.Write(LogLevel.Info, "crash-app: starting, and crashing on purpose");
            return s_nothing.Value;
        }

        private sealed class Holder
        {
            public int Value = 1;
        }
    }
}
