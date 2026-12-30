using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.User.Runtime;

namespace DotOS.Samples.CountApp
{
    /// <summary>With text on its command line it answers in the terminal. Without, it opens a window.</summary>
    public static class Program
    {
        private const int Width = 440;
        private const int Height = 260;

        public static int Main(string[] args) => args.Length != 0 ? CountInTerminal(string.Join(" ", args)) : CountInWindow();

        private static int CountInTerminal(string text)
        {
            if (NativeApi.Console(out var console) != Status.Ok)
                return 1;
            return console.Write(TextCount.Describe(text) + "\n") == Status.Ok ? 0 : 1;
        }

        private static int CountInWindow()
        {
            if (GuiWindow.Open("Count", Width, Height, out var window) != Status.Ok)
                return 1;
            _ = new CountWindow(window);
            window.Show();
            Debug.Print("is open");
            return App.Run() == Status.Ok ? 0 : 1;
        }
    }
}
