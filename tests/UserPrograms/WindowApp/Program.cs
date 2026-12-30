using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Tests.WindowApp
{
    /// <summary>
    /// A window from inside an app (#95), of the colour that its argument names. It says in the log what comes to the window. The key r makes it larger, m moves it, w says how often it woke since the last w, and q ends
    /// the app without closing it.
    /// </summary>
    public static class Program
    {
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
            if (status != Status.Ok)
                return 1;
            window.Shown += () => Debug.Print(name + " is on the screen");
            window.ButtonDown += at => Debug.Print(name + " pressed at " + at.X.ToString() + " " + at.Y.ToString());
            window.FocusChanged += hasFocus => Debug.Print(name + (hasFocus ? " has the keys" : " lost the keys"));
            window.Restored += () => Debug.Print(name + " is back");
            // Once each time that it wakes up.
            var wakes = 0;
            window.Painting += () => wakes++;
            window.KeyDown += key =>
            {
                if (key.IsRepeat)
                    return;
                Debug.Print(name + " key " + key.Character.ToString());
                if (key.Character == 'q')
                    App.Stop();
                if (key.Character == 'w')
                {
                    Debug.Print(name + " woke " + wakes.ToString() + " times");
                    wakes = 0;
                }

                if (key.Character == 'm')
                    window.Move(420, 300);
                if (key.Character == 'r')
                {
                    window.Resize(Width + 100, Height + 100);
                    Paint(window, colour);
                }
            };
            status = App.Run();
            if (window.IsClosed)
                Debug.Print(name + " ends: " + ((ulong)status).ToString());
            return window.IsClosed ? 1 : 0;
        }

        private static Status Paint(Window window, uint colour)
        {
            for (var i = 0; i < window.Pixels.Length; i++)
                window.Pixels[i] = colour;
            return window.Show();
        }
    }
}
