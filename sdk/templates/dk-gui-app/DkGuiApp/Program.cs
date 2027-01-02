using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.User.Runtime;

namespace DkGuiApp
{
    public static class Program
    {
        private const int Width = 280;
        private const int Height = 120;

        /// <summary>Opens the window, and lets events do the rest: the app ends when its last window is closed.</summary>
        public static int Main()
        {
            var status = GuiWindow.Open("DkGuiApp", Width, Height, out var window);
            if (status != Status.Ok)
            {
                Debug.Print("there is no window: " + ((ulong)status).ToString());
                return 1;                   // no screen, or the person took the permission away
            }

            _ = new CounterWindow(window);
            window.Show();
            Debug.Print("is open");
            return App.Run() == Status.Ok ? 0 : 1;
        }
    }
}
