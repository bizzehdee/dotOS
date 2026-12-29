#nullable enable
using System;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>
    /// What is on the screen (#94), for all of Display's threads: the console's text, and the pointer. One thread draws what the others change, so that many changes are
    /// drawn once.
    /// </summary>
    internal sealed class Scene
    {
        private const ulong FrameMilliseconds = 16;
        private const int AbsoluteRange = 32768;            // IInput.PointerAbsolute

        private readonly Notification _changed;
        private readonly PointerPicture _picture = new PointerPicture();
        private Lock _lock;
        private Framebuffer? _screen;
        private Compositor? _compositor;
        private TextScreen? _text;
        private Surface? _console;
        private int _pointerX;
        private int _pointerY;
        private bool _hasPointer;                           // once a mouse has moved
        private bool _isPrompting;

        public Scene(Notification changed) => _changed = changed;

        /// <summary>Goes up when the text was lost, so that Console has to be asked for it again; 0 while there is no screen.</summary>
        public ulong TextGeneration { get; private set; }

        public bool HasScreen
        {
            get
            {
                _lock.Enter();
                var has = _screen != null && !_screen.IsGone;
                _lock.Exit();
                return has;
            }
        }

        public bool TryGetSize(out uint width, out uint height)
        {
            _lock.Enter();
            var screen = _screen;
            width = (uint)(screen?.Width ?? 0);
            height = (uint)(screen?.Height ?? 0);
            _lock.Exit();
            return screen != null;
        }

        /// <summary>Everything is shown there from now on.</summary>
        public void Show(Framebuffer screen)
        {
            _lock.Enter();
            var old = _screen;
            _screen = screen;
            if (_compositor != null && old != null && old.Width == screen.Width && old.Height == screen.Height)
            {
                _compositor.Use(screen);
            }
            else
            {
                _compositor = new Compositor(screen);
                _text = new TextScreen(screen.Width, screen.Height);
                _console = new Surface(_text, 0, 0, screen.Width, screen.Height, true);
                _compositor.Add(_console);
                _pointerX = screen.Width / 2;
                _pointerY = screen.Height / 2;
                PlacePointer();
                TextGeneration++;
            }

            _lock.Exit();
            old?.Close();
            _changed.Signal(1);
        }

        public void Write(string text)
        {
            _lock.Enter();
            if (_text != null && _compositor != null && _console != null)
            {
                _text.Write(text);
                _compositor.Changed(_console, _text.TakeChanged());
            }

            _lock.Exit();
            _changed.Signal(1);
        }

        /// <summary>While a trusted prompt is up nothing covers the console.</summary>
        public void SetPrompting(bool isPrompting)
        {
            _lock.Enter();
            _isPrompting = isPrompting;
            if (_console != null)
            {
                if (isPrompting)
                    _compositor?.Raise(_console);
                else
                    _compositor?.Lower(_console);
            }

            _lock.Exit();
            _changed.Signal(1);
        }

        /// <summary>Whether a key is for the console and not for a window.</summary>
        public bool IsTypingToConsole
        {
            get
            {
                _lock.Enter();
                var isIt = _isPrompting || _compositor?.Focus == null;
                _lock.Exit();
                return isIt;
            }
        }

        public void MovePointer(int dx, int dy) => PointAt(dx, dy, true);

        /// <param name="x">From 0 to 32767 across the screen, and so <paramref name="y"/>.</param>
        public void PlacePointer(int x, int y) => PointAt(x, y, false);

        /// <summary>Draws for ever.</summary>
        public void Draw()
        {
            while (true)
            {
                _changed.Wait(0, out _);
                var begun = Clock.MonotonicNanoseconds;
                _lock.Enter();
                if (_screen != null && !_screen.IsGone)
                    _compositor?.Draw();
                _lock.Exit();

                // The others wait while this draws, so on a slow machine they get as long as it took.
                var took = (Clock.MonotonicNanoseconds - begun) / 1_000_000;
                Thread.Sleep(took > FrameMilliseconds ? took : FrameMilliseconds);
            }
        }

        private void PointAt(int x, int y, bool isRelative)
        {
            _lock.Enter();
            if (_screen != null)
            {
                // The sum of two ints that a driver gave must not run over.
                var toX = isRelative ? (long)_pointerX + x : (long)x * _screen.Width / AbsoluteRange;
                var toY = isRelative ? (long)_pointerY + y : (long)y * _screen.Height / AbsoluteRange;
                _pointerX = Within(toX, _screen.Width);
                _pointerY = Within(toY, _screen.Height);
                _hasPointer = true;
                PlacePointer();
            }

            _lock.Exit();
            _changed.Signal(1);
        }

        private void PlacePointer()
        {
            if (_hasPointer)
                _compositor?.SetPointer(_picture, new Area(_pointerX, _pointerY, _pointerX + PointerPicture.Width, _pointerY + PointerPicture.Height));
        }

        private static int Within(long value, int size) => value < 0 ? 0 : value >= size ? size - 1 : (int)value;
    }
}
