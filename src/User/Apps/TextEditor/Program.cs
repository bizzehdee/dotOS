using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.User.Runtime;

namespace DotOS.TextEditor
{
    /// <summary>The Text Editor (#99).</summary>
    internal static class Program
    {
        private const int Width = 720;
        private const int Height = 480;

        private static int Main()
        {
            var status = GuiWindow.Open("Text Editor", Width, Height, out var window);
            if (status == Status.Ok)
            {
                var editor = new Editor(window);
                window.Show();                      // it is seen before it says so
                Debug.Print("is open");
                status = App.Run();
                editor.End();
            }

            if (status != Status.Ok)
                Debug.Print("ended without its window: " + ((ulong)status).ToString());
            return status == Status.Ok ? 0 : 1;
        }
    }
}
