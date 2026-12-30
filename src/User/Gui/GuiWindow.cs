using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Gui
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
        private Action<Endpoint, string> _picked;       // waits for what the person picks

        private GuiWindow(Window window, Theme theme)
        {
            _window = window;
            Surface = new Surface(theme, window.Width, window.Height);
            _canvas = new Canvas(window.Pixels, window.Width, window.Height);
        }

        /// <summary>The person wants the window closed: whether it is. False for an app that asks first, and calls <see cref="Close"/> later. Without this it is.</summary>
        public Func<bool> Closing { get; set; }

        /// <summary>It gets the keys from now on, or it does not.</summary>
        public Action<bool> FocusChanged { get; set; }

        /// <summary>A key that no widget wanted.</summary>
        public Action<KeyPress> KeyPressed { get; set; }

        public bool IsClosed => _isClosed;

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
        /// <param name="kind">The person can give it another size unless this is <see cref="WindowKind.Fixed"/>.</param>
        /// <param name="changed">As for <see cref="Window.Open"/>, for an app that calls <see cref="Update"/> and not <see cref="Run"/>.</param>
        public static Status Open(string title, int width, int height, out GuiWindow window, Theme theme = null, WindowKind kind = WindowKind.Resizable,
            Notification changed = default)
        {
            window = null;
            if (theme == null)
            {
                var loaded = SystemFonts.Load(out var sans, out var mono);
                if (loaded != Status.Ok)
                    return loaded;
                theme = Theme.Light(sans.At(SystemFonts.UsualPixels), mono.At(SystemFonts.UsualPixels));
            }

            var status = Window.Open(title, width, height, out var opened, kind, changed);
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
        /// <param name="picked">Called on the window's thread with the file, which the app closes, and its name; with null when the person picked none.</param>
        public Status PickFile(PickKind kind, string name, Action<OpenedFile, string> picked) => kind == PickKind.Folder ? Status.InvalidArgument
            : Pick(kind, name ?? string.Empty, (session, given) =>
            {
                OpenedFile file = null;
                if (session.IsValid && OpenedFile.From(session, out file) != Status.Ok)
                    new OpenedDirectory(session).Close();
                picked(file, given);
            });

        /// <summary>As <see cref="PickFile"/> for a folder, in which the app can read and change everything.</summary>
        public Status PickFolder(Action<OpenedDirectory, string> picked) =>
            Pick(PickKind.Folder, string.Empty, (session, given) => picked(session.IsValid ? new OpenedDirectory(session) : null, given));

        /// <summary><see cref="Run"/> returns after what is being done now.</summary>
        public void Close() => _isClosed = true;

        /// <summary>For an app with a loop of its own: the window goes now.</summary>
        public void End()
        {
            _isClosed = true;
            _window.Close();
        }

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
            return Update();
        }

        /// <summary>For an app that waits by itself: deals with all that happened, and shows what changed.</summary>
        public Status Update()
        {
            var status = Status.Ok;
            while (!_isClosed && (status = _window.Next(out var input)) == Status.Ok)
                Take(input);
            TakePicked();
            return IsUsable(status) ? Show() : status;
        }

        private Status Pick(PickKind kind, string name, Action<Endpoint, string> picked)
        {
            if (_picked != null)
                return Status.AlreadyExists;
            var status = _window.PickFile(kind, name);
            if (status == Status.Ok)
                _picked = picked;
            return status;
        }

        private void TakePicked()
        {
            if (_picked == null || _isClosed)
                return;
            var status = NativeApi.Picked(out var session, out var name);
            if (status == Status.WouldBlock)
                return;
            // Before the call, which may ask for another.
            var picked = _picked;
            _picked = null;
            picked(session, name);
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
                    var key = new KeyPress(input.Code, input.Modifiers, input.Character);
                    if (!Surface.KeyDown(key))
                        KeyPressed?.Invoke(key);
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
                case WindowEventKind.FocusGained:
                    FocusChanged?.Invoke(true);
                    break;
                case WindowEventKind.FocusLost:
                    FocusChanged?.Invoke(false);
                    break;
                case WindowEventKind.ResizeWanted:
                    Resize(input.X, input.Y);
                    break;
                case WindowEventKind.CloseWanted:
                    _isClosed |= Closing == null || Closing();
                    break;
            }
        }
    }
}
