using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.User.Runtime;

namespace DotOS.Samples.StopwatchApp
{
    /// <summary>Opens the window, and lets events do the rest.</summary>
    public static class Program
    {
        private const int Width = 260;
        private const int Height = 280;

        public static int Main()
        {
            if (GuiWindow.Open("Stopwatch", Width, Height, out var window) != Status.Ok)
                return 1;
            _ = new StopwatchWindow(window, () => Clock.MonotonicNanoseconds);
            window.Show();
            Debug.Print("is open");
            return App.Run() == Status.Ok ? 0 : 1;
        }
    }
}
