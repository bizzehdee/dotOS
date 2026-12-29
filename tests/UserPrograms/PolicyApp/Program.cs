using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.PolicyApp
{
    /// <summary>
    /// Least privilege from inside an app (#59): its manifest declares only Time, so it holds its ApiNative endpoint, its Name
    /// identity and Time; Console's slot is empty, and it gets no network (#90) and no windows (#95). Exits 0 when all of that holds.
    /// </summary>
    public static class Program
    {
        public static int Main()
        {
            var holds = InitialHandles.Describe();
            Debug.Print("holds " + holds);
            var ok = holds == "endpoint(send) endpoint(send) endpoint(send) -";
            ok &= NativeApi.Time(out var time) == Status.Ok && time.Monotonic(out var now) == Status.Ok && now > 0;
            ok &= NativeApi.Console(out _) == Status.NotFound && Window.Open("none", 10, 10, out _) == Status.NotFound && NativeApi.Network(out _) == Status.NotFound;
            Debug.Print(ok ? "holds only what its manifest declares, and Time works" : "failed");
            return ok ? 0 : 1;
        }
    }
}
