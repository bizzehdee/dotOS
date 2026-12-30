using System;
using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>
    /// A window with widgets. <see cref="Run"/> is the app's loop: it gives events to the widgets, and shows what they paint. It goes on when the Display subsystem was started
    /// again. Everything about it, and in it, is for the thread that calls that.
    /// </summary>
    public sealed class GuiWindow
    {
        // Whoever waits does not hear of a Display that was started again, so it asks this often.
        private const ulong WaitNanoseconds = 1_000_000_000;
        private const byte LeftButton = 0;

        private readonly Window _window;
        private Canvas _canvas;
        private bool _isClosed;

        private GuiWindow(Window window, Theme theme)
        {
            _window = window;
            Surface = new Surface(theme, window.Width, window.Height);
            _canvas = new Canvas(window.Pixels, window.Width, window.Height);
        }

        /// <summary>What is in it, and what is open above that.</summary>
        public Surface Surface { get; }

        public Widget Content
        {
            get => Surface.Content;
            set => Surface.Content = value;
        }

        /// <summary>
        /// A window, seen once <see cref="Run"/> begins. As <see cref="Window.Open"/> gives it, and what <see cref="NativeApi.Font"/> gives when there is no
        /// <paramref name="theme"/>: then it is a light one with the system's fonts.
        /// </summary>
        public static Status Open(string title, int width, int height, out GuiWindow window, Theme theme = null)
        {
            window = null;
            if (theme == null)
            {
                var loaded = SystemFonts.Load(out var sans, out var mono);
                if (loaded != Status.Ok)
                    return loaded;
                theme = Theme.Light(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels));
            }

            var status = Window.Open(title, width, height, out var opened);
            if (status == Status.Ok)
                window = new GuiWindow(opened, theme);
            return status;
        }

        public Status SetTitle(string title) => _window.SetTitle(title);

        public void Resize(int width, int height)
        {
            _window.Resize(width, height);
            _canvas = new Canvas(_window.Pixels, width, height);
            Surface.Resize(width, height);
        }

        /// <summary><see cref="Run"/> returns after what is being done now.</summary>
        public void Close() => _isClosed = true;

        /// <summary>Until <see cref="Close"/>: Ok then, or why there is no window any more.</summary>
        public Status Run()
        {
            var status = Status.Ok;
            while (!_isClosed && IsUsable(status))
                status = Step(WaitNanoseconds);

            _window.Close();
            return _isClosed ? Status.Ok : status;
        }

        /// <summary>For an app with a loop of its own, instead of <see cref="Run"/>: shows what changed, waits this long for something to happen, and deals with that.</summary>
        public Status Step(ulong nanoseconds)
        {
            var status = Show();
            if (!IsUsable(status))
                return status;
            _window.Wait(nanoseconds, out _);
            while (!_isClosed && (status = _window.Next(out var input)) == Status.Ok)
                Take(input);
            return IsUsable(status) ? Show() : status;
        }

        // Without a Display for a moment, or no event left.
        private static bool IsUsable(Status status) => status is Status.Ok or Status.WouldBlock or Status.PeerDied;

        private Status Show()
        {
            var area = Surface.Paint(_canvas);
            return area.IsEmpty ? Status.Ok : _window.Show(area.Left, area.Top, area.Width, area.Height);
        }

        private void Take(WindowInput input)
        {
            switch (input.Kind)
            {
                case WindowEventKind.KeyDown:
                case WindowEventKind.KeyRepeat:
                    Surface.KeyDown(new KeyPress(input.Code, input.Modifiers, input.Character));
                    break;
                case WindowEventKind.PointerMove:
                    Surface.PointerMove(input.X, input.Y);
                    break;
                case WindowEventKind.ButtonDown when input.Button == LeftButton:
                    Surface.PointerDown(input.X, input.Y, input.Modifiers);
                    break;
                case WindowEventKind.ButtonUp when input.Button == LeftButton:
                    Surface.PointerUp(input.X, input.Y);
                    break;
                case WindowEventKind.Wheel:
                    // A wheel's event says how far, not where: where the pointer was last.
                    Surface.Wheel(input.Y);
                    break;
                case WindowEventKind.PointerLeft:
                    Surface.PointerMove(-1, -1);
                    break;
            }
        }
    }
}
