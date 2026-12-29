using System;
using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.WindowApp
{
    /// <summary>
    /// A window from inside an app (#95), of the colour that its argument names. It says in the log what comes to the window. The key r makes it larger, m moves it, and q ends
    /// the app without closing it.
    /// </summary>
    public static class Program
    {
        private const ulong Second = 1_000_000_000;
        private const int Width = 200;
        private const int Height = 120;

        public static int Main(string[] args)
        {
            var name = args.Length == 1 ? args[0] : "white";
            var colour = name == "red" ? 0xE00000u : name == "blue" ? 0x0000E0u : 0xF0F0F0u;
            var status = Window.Open(name, Width, Height, out var window);
            if (status == Status.Ok)
                status = Paint(window, colour);
            Debug.Print(name + (status == Status.Ok ? " is open" : " has no window: " + ((ulong)status).ToString()));
            while (status == Status.Ok)
            {
                window.Wait(Second, out var bits);
                if ((bits & IAppDisplay.ShownBit) != 0)
                    Debug.Print(name + " is on the screen");
                while ((status = window.Next(out var input)) == Status.Ok)
                {
                    var what = input.Kind switch
                    {
                        WindowEventKind.KeyDown => "key " + input.Character.ToString(),
                        WindowEventKind.ButtonDown => "pressed at " + input.X.ToString() + " " + input.Y.ToString(),
                        WindowEventKind.FocusGained => "has the keys",
                        WindowEventKind.FocusLost => "lost the keys",
                        _ => null,
                    };
                    if (what != null)
                        Debug.Print(name + " " + what);
                    if (input.Kind != WindowEventKind.KeyDown)
                        continue;
                    if (input.Character == 'q')
                        return 0;
                    if (input.Character == 'm')
                        window.Move(420, 300);
                    if (input.Character == 'r')
                    {
                        window.Resize(Width + 100, Height + 100);
                        Paint(window, colour);
                    }
                }

                if (status is Status.WouldBlock or Status.PeerDied)
                    status = Status.Ok;
            }

            Debug.Print(name + " ends: " + ((ulong)status).ToString());
            return 1;
        }

        private static Status Paint(Window window, uint colour)
        {
            for (var i = 0; i < window.Pixels.Length; i++)
                window.Pixels[i] = colour;
            return window.Show();
        }
    }
}
