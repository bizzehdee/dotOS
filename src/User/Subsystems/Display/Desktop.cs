#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>
    /// The console and the windows of apps on one screen (#95): who has which, who gets what is typed, and where the pointer is. For one thread at a time
    /// (<see cref="Scene"/> has the lock). Tested on the host.
    /// </summary>
    internal sealed class Desktop
    {
        public const int MaxAppWindows = 16;
        public const int MaxWindows = 64;

        /// <summary>How many screens full of pixels the buffers of one app may have, and those of all.</summary>
        public const int MaxAppScreens = 2;
        public const int MaxScreens = 8;

        /// <summary>That much of a window stays on the screen.</summary>
        public const int StaysVisible = 32;

        private const int AbsoluteRange = 32768;            // IInput.PointerAbsolute
        private const int CascadeStep = 32;
        private const int CascadeLength = 8;
        private const int MaxKeys = 256;
        private const int MaxButtons = 8;

        private readonly int _width;
        private readonly int _height;
        private readonly Compositor _compositor;
        private readonly Surface _console;
        private readonly PointerPicture _picture = new PointerPicture();
        private readonly List<AppWindows> _apps = new List<AppWindows>();
        private readonly bool[] _isDown = new bool[MaxKeys];           // pressed since the keys go where they go now
        private readonly bool[] _isHeld = new bool[MaxButtons];
        private Window? _focus;                             // null for the console
        private Window? _under;                             // where the pointer was last
        private Window? _grabbed;                           // where a button that is held was pressed
        private bool _isGrabbed;                            // one is held, over a window or not
        private bool _isPrompting;
        private bool _hasPointer;                           // once a mouse has moved
        private int _x;
        private int _y;
        private int _count;
        private int _opened;
        private long _bytes;
        private ulong _presses;

        public Desktop(IScreen screen, IPixels console)
        {
            _width = screen.Width;
            _height = screen.Height;
            _compositor = new Compositor(screen);
            _console = new Surface(console, 0, 0, _width, _height, true);
            _compositor.Add(_console);
            _x = _width / 2;
            _y = _height / 2;
        }

        public void Use(IScreen screen) => _compositor.Use(screen);

        public void ConsoleChanged(Area part) => _compositor.Changed(_console, part);

        /// <summary>Brings the screen up to date, and tells the apps whose pictures are on it now.</summary>
        public void Draw()
        {
            _compositor.Draw();
            foreach (var app in _apps)
            {
                foreach (var window in app.Windows)
                {
                    if (window.IsWaiting)
                        window.Changed.Signal(IAppDisplay.ShownBit);
                    window.IsWaiting = false;
                }
            }
        }

        /// <summary>An app may have windows from now on; one that may already keeps those it has, unless it has ended since.</summary>
        /// <param name="life">This one's from now on.</param>
        public void OpenApp(ulong id, string name, Notification life)
        {
            var app = Find(id);
            if (app != null && app.Life.Signal(0) == Status.Ok)
            {
                app.Life.Close();
                app.Life = life;
                return;
            }

            if (app != null)
                End(app);
            _apps.Add(new AppWindows(id, name, life, _presses));
        }

        public void EndAll()
        {
            while (_apps.Count != 0)
                End(_apps[_apps.Count - 1]);
        }

        /// <summary>Takes away what belongs to apps that have ended.</summary>
        public void Sweep()
        {
            for (var i = _apps.Count - 1; i >= 0; i--)
            {
                if (_apps[i].Life.Signal(0) != Status.Ok)
                    End(_apps[i]);
            }
        }

        /// <param name="changed">This one's when it is Ok.</param>
        public Status Open(ulong id, string title, Notification changed, out ulong window)
        {
            window = 0;
            var app = Find(id);
            if (app == null)
                return Status.PeerDied;
            if (title == null || title.Length > IAppDisplay.MaxTitle)
                return Status.InvalidArgument;
            if (app.Windows.Count == MaxAppWindows || _count == MaxWindows)
                return Status.QuotaExceeded;
            window = ++app.LastWindow;
            app.Windows.Add(new Window(window, app, title, changed));
            _count++;
            return Status.Ok;
        }

        public Status Close(ulong id, ulong window)
        {
            var status = Find(id, window, out var found);
            if (found != null)
                Close(found);
            return status;
        }

        public Status SetTitle(ulong id, ulong window, string title)
        {
            var status = Find(id, window, out var found);
            if (found == null)
                return status;
            if (title == null || title.Length > IAppDisplay.MaxTitle)
                return Status.InvalidArgument;
            found.Title = title;
            return Status.Ok;
        }

        public Status Move(ulong id, ulong window, int x, int y)
        {
            var status = Find(id, window, out var found);
            if (found == null)
                return status;
            if (found.Surface == null)
                return Status.WouldBlock;
            Place(found.Surface, x, y);
            MovedUnderPointer();
            return Status.Ok;
        }

        /// <param name="buffer">This one's when it is Ok.</param>
        /// <param name="replaced">Nobody's any more.</param>
        public Status Present(ulong id, ulong window, PageBuffer buffer, uint width, uint height, ReadOnlySpan<byte> areas, out PageBuffer? replaced)
        {
            replaced = null;
            var status = Find(id, window, out var found);
            if (found == null)
                return status;
            if (width == 0 || height == 0 || width > _width || height > _height || (long)width * height * IAppDisplay.BytesPerPixel > buffer.Length
                || areas.Length % IAppDisplay.AreaBytes != 0 || areas.Length > IAppDisplay.MaxAreas * IAppDisplay.AreaBytes)
                return Status.InvalidArgument;
            // By what the buffer has, not by what is seen of it: Display pays for all of it.
            var more = (long)buffer.Length - (found.Buffer?.Length ?? 0);
            var screen = RoundedToPages((long)_width * _height * IAppDisplay.BytesPerPixel);
            if (more > 0 && (found.App.Bytes + more > MaxAppScreens * screen || _bytes + more > MaxScreens * screen))
                return Status.QuotaExceeded;
            found.App.Bytes += more;
            _bytes += more;
            replaced = found.Buffer;
            found.Buffer = buffer;
            found.IsWaiting = true;
            var picture = new WindowPicture(buffer, (int)width);
            if (found.Surface == null)
            {
                Show(found, picture, (int)width, (int)height);
                return Status.Ok;
            }

            if (_compositor.Replace(found.Surface, picture, (int)width, (int)height))
            {
                Place(found.Surface, found.Surface.Area.Left, found.Surface.Area.Top);
                MovedUnderPointer();
            }
            else if (areas.Length == 0)
            {
                _compositor.Changed(found.Surface, new Area(0, 0, (int)width, (int)height));
            }

            for (var i = 0; i < areas.Length; i += IAppDisplay.AreaBytes)
            {
                var left = Number(areas, i);
                var top = Number(areas, i + 2);
                _compositor.Changed(found.Surface, new Area(left, top, left + Number(areas, i + 4), top + Number(areas, i + 6)));
            }

            return Status.Ok;
        }

        public Status NextEvent(ulong id, ulong window, out WindowEvent value)
        {
            value = default;
            var status = Find(id, window, out var found);
            return found == null ? status : found.Events.TryTake(out value) ? Status.Ok : Status.WouldBlock;
        }

        /// <summary>A key; whether it is one to give to the console.</summary>
        public bool Key(InputEventKind kind, KeyCode code, Modifiers modifiers, char character)
        {
            var key = (int)code;
            if (kind == InputEventKind.KeyDown)
            {
                _presses++;
                if (key < MaxKeys)
                    _isDown[key] = true;
            }
            else if (key >= MaxKeys || !_isDown[key])
            {
                return false;                               // somebody else got the press
            }
            else if (kind == InputEventKind.KeyUp)
            {
                _isDown[key] = false;
            }

            var target = _isPrompting ? null : _focus;
            if (target == null)
                return kind != InputEventKind.KeyUp && character != '\0';
            Tell(target, new WindowEvent
            {
                Kind = kind == InputEventKind.KeyDown ? WindowEventKind.KeyDown : kind == InputEventKind.KeyUp ? WindowEventKind.KeyUp : WindowEventKind.KeyRepeat,
                Code = code, Modifiers = modifiers, Character = character,
            });
            return false;
        }

        // The sum of two ints that a driver gave must not run over.
        public void PointerBy(int dx, int dy, Modifiers modifiers) => PointerTo((long)_x + dx, (long)_y + dy, modifiers);

        /// <param name="x">From 0 to 32767 across the screen, and so <paramref name="y"/>.</param>
        public void PointerAt(int x, int y, Modifiers modifiers) => PointerTo((long)x * _width / AbsoluteRange, (long)y * _height / AbsoluteRange, modifiers);

        public void Button(byte button, bool isDown, Modifiers modifiers)
        {
            if (button >= MaxButtons || _isHeld[button] == isDown)
                return;
            _isHeld[button] = isDown;
            if (isDown)
                _presses++;
            // The first one that is pressed says where all go until none is held.
            if (isDown && !_isGrabbed)
            {
                _isGrabbed = true;
                _grabbed = WindowUnderPointer();
                if (!_isPrompting)
                {
                    if (_grabbed != null)
                        _compositor.Raise(_grabbed.Surface!);
                    SetFocus(_grabbed);
                }
            }

            if (_grabbed != null)
                Tell(_grabbed, AtPointer(_grabbed, isDown ? WindowEventKind.ButtonDown : WindowEventKind.ButtonUp, modifiers, button));
            foreach (var each in _isHeld)
            {
                if (each)
                    return;
            }

            _isGrabbed = false;
            _grabbed = null;
            MovedUnderPointer();
        }

        public void Wheel(int dx, int dy, Modifiers modifiers)
        {
            var target = _isGrabbed ? _grabbed : WindowUnderPointer();
            if (target != null)
                Tell(target, new WindowEvent { Kind = WindowEventKind.Wheel, Modifiers = modifiers, X = dx, Y = dy });
        }

        /// <summary>While a trusted prompt is up nothing covers the console, and no window gets anything.</summary>
        public void SetPrompting(bool isPrompting)
        {
            if (_isPrompting == isPrompting)
                return;
            // A key that was held must not become part of the answer, nor one of the answer part of the window's.
            ForgetKeys();
            if (isPrompting)
            {
                if (_focus != null)
                    Tell(_focus, new WindowEvent { Kind = WindowEventKind.FocusLost });
                _isPrompting = true;
                _grabbed = null;
                _compositor.Raise(_console);
            }
            else
            {
                _isPrompting = false;
                _compositor.Lower(_console);
                if (_focus != null)
                    Tell(_focus, new WindowEvent { Kind = WindowEventKind.FocusGained });
            }

            MovedUnderPointer();
        }

        private static int Number(ReadOnlySpan<byte> bytes, int at) => bytes[at] | bytes[at + 1] << 8;

        private static long RoundedToPages(long bytes) => (bytes + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes * PageBuffer.PageBytes;

        private AppWindows? Find(ulong id)
        {
            foreach (var app in _apps)
            {
                if (app.Id == id)
                    return app;
            }

            return null;
        }

        private Status Find(ulong id, ulong window, out Window? found)
        {
            found = null;
            var app = Find(id);
            if (app == null)
                return Status.PeerDied;
            foreach (var each in app.Windows)
            {
                if (each.Id == window)
                    found = each;
            }

            return found == null ? Status.NotFound : Status.Ok;
        }

        private void End(AppWindows app)
        {
            while (app.Windows.Count != 0)
                Close(app.Windows[app.Windows.Count - 1]);
            app.Life.Close();
            _apps.Remove(app);
        }

        private void Close(Window window)
        {
            window.App.Windows.Remove(window);
            _count--;
            if (window.Buffer != null)
            {
                window.App.Bytes -= window.Buffer.Length;
                _bytes -= window.Buffer.Length;
            }

            if (window.Surface != null)
                _compositor.Remove(window.Surface);
            if (_under == window)
                _under = null;
            if (_grabbed == window)
                _grabbed = null;
            // The keys go to another window of the same app, as after a dialogue, or to the console. Not to whichever window is next: nobody chose that one.
            if (_focus == window)
            {
                _focus = null;
                ForgetKeys();
                for (var i = window.App.Windows.Count - 1; i >= 0 && _focus == null && !_isPrompting; i--)
                {
                    if (window.App.Windows[i].Surface != null)
                        SetFocus(window.App.Windows[i]);
                }
            }

            window.Buffer?.Close();
            window.Changed.Close();
            MovedUnderPointer();
        }

        private void Show(Window window, WindowPicture picture, int width, int height)
        {
            var step = _opened++ % CascadeLength * CascadeStep + CascadeStep;
            var surface = new Surface(picture, 0, 0, width, height, true) { Tag = window };
            window.Surface = surface;
            var takesFocus = !_isPrompting && (_presses == window.App.OpenedAt || (_focus != null && _focus.App == window.App));
            _compositor.Add(surface);
            Place(surface, step, step);
            if (takesFocus)
                SetFocus(window);
            else if (_focus != null)
                _compositor.Raise(_focus.Surface!);
            if (_isPrompting)
                _compositor.Raise(_console);
            MovedUnderPointer();
        }

        private void Place(Surface surface, int x, int y) =>
            _compositor.Move(surface, Within(x, StaysVisible - surface.Area.Width, _width - StaysVisible), Within(y, 0, _height - StaysVisible));

        private void SetFocus(Window? window)
        {
            if (_focus == window)
                return;
            ForgetKeys();
            if (_focus != null)
                Tell(_focus, new WindowEvent { Kind = WindowEventKind.FocusLost });
            _focus = window;
            if (window != null)
                Tell(window, new WindowEvent { Kind = WindowEventKind.FocusGained });
        }

        private void ForgetKeys() => Array.Clear(_isDown, 0, _isDown.Length);

        private Window? WindowUnderPointer() => _hasPointer ? _compositor.At(_x, _y)?.Tag as Window : null;

        private void PointerTo(long x, long y, Modifiers modifiers)
        {
            _hasPointer = true;
            _x = Within(x, 0, _width - 1);
            _y = Within(y, 0, _height - 1);
            _compositor.SetPointer(_picture, new Area(_x, _y, _x + PointerPicture.Width, _y + PointerPicture.Height));
            MovedUnderPointer();
            var target = _isGrabbed ? _grabbed : _under;
            if (target != null)
                Tell(target, AtPointer(target, WindowEventKind.PointerMove, modifiers, 0));
        }

        // Another window may be under the pointer now, because it moved or because they did.
        private void MovedUnderPointer()
        {
            if (_isGrabbed && _grabbed != null)
                return;
            var under = WindowUnderPointer();
            if (_under != null && _under != under)
                Tell(_under, new WindowEvent { Kind = WindowEventKind.PointerLeft });
            _under = under;
        }

        private WindowEvent AtPointer(Window window, WindowEventKind kind, Modifiers modifiers, byte button) => new WindowEvent
        {
            Kind = kind, Modifiers = modifiers, X = _x - window.Surface!.Area.Left, Y = _y - window.Surface.Area.Top, Button = button,
        };

        private static void Tell(Window window, in WindowEvent value)
        {
            window.Events.Add(value);
            window.Changed.Signal(IAppDisplay.EventBit);
        }

        private static int Within(long value, int least, int most) => value > most ? most : value < least ? least : (int)value;
    }
}
