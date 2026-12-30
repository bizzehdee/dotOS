using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Gui
{
    /// <summary>
    /// A window with widgets: they get its events while <see cref="App.Run"/> runs, and what they changed is painted after that. Everything about it, and in it, is for the app's
    /// thread.
    /// </summary>
    public sealed class GuiWindow
    {
        private const byte LeftButton = 0;

        private readonly Window _window;
        private Canvas _canvas;

        private GuiWindow(Window window, Theme theme)
        {
            _window = window;
            Surface = new Surface(theme, window.Width, window.Height);
            _canvas = new Canvas(window.Pixels, window.Width, window.Height);
            window.KeyDown += key =>
            {
                var press = new KeyPress(key.Code, key.Modifiers, key.Character);
                if (!Surface.KeyDown(press))
                    KeyPressed?.Invoke(press);
            };
            window.PointerMoved += pointer => Surface.PointerMove(pointer.X, pointer.Y);
            window.PointerLeft += () => Surface.PointerMove(-1, -1);
            window.ButtonDown += pointer =>
            {
                if (pointer.Button == LeftButton)
                    Surface.PointerDown(pointer.X, pointer.Y, pointer.Modifiers);
            };
            window.ButtonUp += pointer =>
            {
                if (pointer.Button == LeftButton)
                    Surface.PointerUp(pointer.X, pointer.Y);
            };
            // It says how far, not where: where the pointer was last.
            window.WheelTurned += (_, down) => Surface.Wheel(down);
            window.ResizeRequested += Resize;
            window.Painting += () => Show();
        }

        /// <summary>The person wants the window closed. It closes unless somebody calls <see cref="CloseRequest.Cancel"/>, as an app that asks first does.</summary>
        public event Action<CloseRequest> CloseRequested
        {
            add => _window.CloseRequested += value;
            remove => _window.CloseRequested -= value;
        }

        /// <summary>It is closed, by whomever, or lost.</summary>
        public event Action Closed
        {
            add => _window.Closed += value;
            remove => _window.Closed -= value;
        }

        /// <summary>Whether it gets the keys from now on.</summary>
        public event Action<bool> FocusChanged
        {
            add => _window.FocusChanged += value;
            remove => _window.FocusChanged -= value;
        }

        /// <summary>A key that no widget wanted.</summary>
        public event Action<KeyPress> KeyPressed;

        public bool IsClosed => _window.IsClosed;

        /// <summary>As <see cref="Window.Failure"/>.</summary>
        public Status Failure => _window.Failure;

        /// <summary>What is in it, and what is open above that.</summary>
        public Surface Surface { get; }

        public Widget Content
        {
            get => Surface.Content;
            set => Surface.Content = value;
        }

        /// <summary>
        /// A window, seen once <see cref="App.Run"/> runs or <see cref="Show"/> is called. As <see cref="Window.Open"/> gives it, and what <see cref="NativeApi.Font"/> gives when there is no
        /// <paramref name="theme"/>: then it is a light one with the system's fonts.
        /// </summary>
        /// <param name="kind">The person can give it another size unless this is <see cref="WindowKind.Fixed"/>.</param>
        public static Status Open(string title, int width, int height, out GuiWindow window, Theme theme = null, WindowKind kind = WindowKind.Resizable)
        {
            window = null;
            if (theme == null)
            {
                var loaded = SystemFonts.Load(out var sans, out var mono);
                if (loaded != Status.Ok)
                    return loaded;
                theme = Theme.Light(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels));
            }

            var status = Window.Open(title, width, height, out var opened, kind);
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

        /// <summary>
        /// Asks the person for a file outside the app's own directory (#186), in a window of the system's, and returns at once. The app gets that file and no other, for as long
        /// as it has it open. Not Ok as <see cref="NativeApi.PickFile"/>; then nothing is called.
        /// </summary>
        /// <param name="kind">Any but <see cref="PickKind.Folder"/>.</param>
        /// <param name="name">What to call a file that is saved, as a proposal.</param>
        /// <param name="picked">Called with the file, which the app closes, and its name; with null when the person picked none.</param>
        public Status PickFile(PickKind kind, string name, Action<OpenedFile, string> picked) => kind == PickKind.Folder ? Status.InvalidArgument
            : _window.PickFile(kind, name ?? string.Empty, (session, given) =>
            {
                OpenedFile file = null;
                if (session.IsValid && OpenedFile.From(session, out file) != Status.Ok)
                    new OpenedDirectory(session).Close();
                picked(file, given);
            });

        /// <summary>As <see cref="PickFile"/> for a folder, in which the app can read and change everything.</summary>
        public Status PickFolder(Action<OpenedDirectory, string> picked) =>
            _window.PickFile(PickKind.Folder, string.Empty, (session, given) => picked(session.IsValid ? new OpenedDirectory(session) : null, given));

        public void Close() => _window.Close();

        /// <summary>Shows what changed now, not when the event that is being handled is over.</summary>
        public Status Show()
        {
            if (IsClosed)
                return Status.PeerDied;
            var area = Surface.Paint(_canvas);
            return area.IsEmpty ? Status.Ok : _window.Show(area.Left, area.Top, area.Width, area.Height);
        }
    }
}
