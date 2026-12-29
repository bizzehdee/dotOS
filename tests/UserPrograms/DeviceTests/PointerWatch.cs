using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.DeviceTests
{
    /// <summary>Says in the log what the pointer does (#83), for a test on the host that moves it. Initial handle 3: Input, as Display; the next: Input, as any subscriber.</summary>
    internal static class PointerWatch
    {
        public static int Run()
        {
            var input = new InputProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant)));
            var ready = Notification.Create(out var status);
            var subscription = 0UL;
            if (status == Status.Ok)
                status = input.Subscribe(ready.ForSignalling(out _), out subscription);
            // What nobody but Display may get while it runs.
            var others = new InputProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1)));
            ulong other = 0;
            if (status == Status.Ok)
                status = others.Subscribe(ready.ForSignalling(out _), out other);
            while (status == Status.Ok)
            {
                if (others.Next(other, out _, out _, out _, out _, out _, out _, out _) == Status.Ok)
                    Debug.Print("an event went past Display");
                while (input.Next(subscription, out var kind, out _, out _, out _, out var x, out var y, out var button) == Status.Ok)
                {
                    var what = kind switch
                    {
                        InputEventKind.PointerMove => "moved " + x + " " + y,
                        InputEventKind.PointerAbsolute => "is at " + x + " " + y,
                        InputEventKind.Button => "button " + button + (y != 0 ? " down" : " up"),
                        InputEventKind.Wheel => "wheel " + x + " " + y,
                        _ => null,
                    };
                    if (what != null)
                        Debug.Print("the pointer " + what);
                }

                status = ready.Wait(0, out _);
            }

            Debug.Print("the pointer is not watched: " + ((ulong)status).ToString());
            return 1;
        }
    }
}
