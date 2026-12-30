#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// The console and the windows of apps on one screen (#95): who has which, who gets what is typed, and where the pointer is. For one thread at a time
    /// (<see cref="Scene"/> has the lock). Tested on the host.
    /// </summary>
    internal sealed partial class Desktop
    {
        public const int MaxAppWindows = 16;
        public const int MaxWindows = 64;

        /// <summary>How many screens full of pixels the buffers of one app may have, and those of all.</summary>
        public const int MaxAppScreens = 2;
        public const int MaxScreens = 8;

        /// <summary>That much of a window stays on the screen.</summary>
        public const int StaysVisible = 32;

        private const ulong FirstApp = 1UL << 32;           // below are the badges of the system's own at ApiNative
        private const int AbsoluteRange = 32768;            // IInput.PointerAbsolute
        private const int CascadeStep = 32;
        private const int CascadeLength = 8;
        private const int MaxKeys = 256;
        private const int MaxButtons = 8;
        private const byte LeftButton = 0;
        private const int DeafSweeps = 8;                   // of AppSessions, four a second
        private const int LostSweeps = 40;                  // without a desktop, before the console comes back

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
        private bool _hasPointer;                           // once a mouse has moved
        private Window? _pulled;                            // by its frame, with the button that is held
        private Notification _desktop;                      // the program that has the bar and the background (#97)
        private bool _hasDesktop;                           // it is there instead of the console
        private int _sweepsLost;
        private int _barHeight;
        private List<Window>? _switching;                   // while Alt is held after Alt+Tab: the one used last first
        private bool _isGuiAlone;                           // nothing else since the key was pressed
        private ulong _uses;
        private ulong _numbers;
        private int _x;
        private int _y;
        private int _count;
        private int _opened;
        private long _bytes;
        private ulong _presses;
        private Window? _expected;                          // came while the screen was covered, and would have had the keys
        private ulong _dialogFor;                           // the app that has the system's file dialog opened (#186); 0 without one

        public Desktop(IScreen screen, IPixels console, ScreenLock screenLock)
        {
            _lock = screenLock;
            _width = screen.Width;
            _height = screen.Height;
            _compositor = new Compositor(screen);
            _console = new Surface(console, 0, 0, _width, _height, true);
            _compositor.Add(_console);
            _x = _width / 2;
            _y = _height / 2;
            UpdateCover();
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
                    if (!window.IsWaiting)
                        continue;
                    window.IsWaiting = false;
                    window.IsShown = true;
                    window.Changed.Signal(IAppDisplay.EventBit);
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
                // The desktop's session outlives it. What one left that has ended would take the room of the next one's.
                for (var i = app.Windows.Count - 1; i >= 0; i--)
                {
                    if (app.Windows[i].Changed.Signal(0) != Status.Ok)
                        Close(app.Windows[i]);
                }

                // A program of the system's that was started again, as the person asked (#99).
                if (id < FirstApp && app.Windows.Count == 0)
                    app.OpenedAt = _presses;
                return;
            }

            if (app != null)
                End(app);
            _apps.Add(new AppWindows(id, name, life, _presses));
        }

        /// <summary>The next window of the system's file dialog is for this app (#186).</summary>
        public void ExpectFileDialog(ulong app) => _dialogFor = app;

        public void EndAll()
        {
            while (_apps.Count != 0)
                End(_apps[_apps.Count - 1]);
            // The desktop is not known to the next one either.
            TellDesktop(IDisplay.WindowsBit);
            if (_desktop.IsValid)
                _desktop.Close();
            _desktop = default;
        }

        /// <summary>Takes away what belongs to apps that have ended. Four times a second.</summary>
        public void Sweep()
        {
            for (var i = _apps.Count - 1; i >= 0; i--)
            {
                if (_apps[i].Life.Signal(0) != Status.Ok)
                {
                    End(_apps[i]);
                    continue;
                }

                if (_apps[i].Id < FirstApp && _apps[i].Id != INativeApi.DesktopBadge)
                    SweepProgram(_apps[i]);
                foreach (var window in _apps[i].Windows)
                {
                    if (window.SweepsDeaf is >= 0 and < DeafSweeps)
                        window.SweepsDeaf++;
                }
            }

            SweepDesktop();
            TickCover();
        }

        // ApiNative keeps the session of a program of the system's (#99), also when that has ended, so its windows are asked whether anybody is there. That wakes whoever is.
        private void SweepProgram(AppWindows program)
        {
            for (var i = program.Windows.Count - 1; i >= 0; i--)
            {
                if (program.Windows[i].Changed.Signal(0) != Status.Ok)
                    Close(program.Windows[i]);
            }
        }

        /// <summary>From now on the one that owns <paramref name="changed"/> is the desktop.</summary>
        /// <param name="changed">This one's from now on.</param>
        public Status AsDesktop(Notification changed)
        {
            // Those of one that has ended. After Display was started again the windows can be here before this.
            if (_desktop.IsValid && _desktop.Signal(0) != Status.Ok)
                EndDesktop();
            if (_desktop.IsValid)
                _desktop.Close();
            _desktop = changed;
            _sweepsLost = 0;
            if (!_hasDesktop)
            {
                _hasDesktop = true;
                ForgetKeys();
                PlaceConsole();
            }

            return Status.Ok;
        }

        public Status WindowAt(uint index, out ulong window, out string app, out string title, out WindowStates states)
        {
            window = 0;
            app = title = string.Empty;
            states = WindowStates.None;
            if (!_desktop.IsValid)
                return Status.PeerDied;
            // By their numbers: which app is the first does not matter to anybody.
            Window? found = null;
            var before = 0UL;
            for (var i = 0U; i <= index; i++)
            {
                found = null;
                foreach (var each in _apps)
                {
                    foreach (var candidate in each.Windows)
                    {
                        if (candidate.HasFrame && candidate.Surface != null && candidate.Number > before && (found == null || candidate.Number < found.Number))
                            found = candidate;
                    }
                }

                if (found == null)
                    return Status.NotFound;
                before = found.Number;
            }

            window = found!.Number;
            app = found.App.Name;
            title = found.Title;
            states = (found == _focus ? WindowStates.Focused : 0) | (found.IsMinimized ? WindowStates.Minimized : 0) | (found.IsMaximized ? WindowStates.Maximized : 0);
            return Status.Ok;
        }

        public Status Activate(ulong window)
        {
            var found = WithNumber(window);
            if (found == null)
                return Status.NotFound;
            EndSwitch();
            Unminimize(found);
            Raise(found);
            if (!_isCovered)
                SetFocus(found);
            MovedUnderPointer();
            return Status.Ok;
        }

        public Status Minimize(ulong window)
        {
            var found = WithNumber(window);
            if (found != null)
                Minimize(found);
            return found == null ? Status.NotFound : Status.Ok;
        }

        public Status AskToClose(ulong window)
        {
            var found = WithNumber(window);
            if (found != null)
                AskToClose(found);
            return found == null ? Status.NotFound : Status.Ok;
        }

        /// <param name="changed">This one's when it is Ok.</param>
        public Status Open(ulong id, string title, WindowKind kind, Notification changed, out ulong window)
        {
            window = 0;
            var app = Find(id);
            if (app == null)
                return Status.PeerDied;
            if (title == null || title.Length > IAppDisplay.MaxTitle)
                return Status.InvalidArgument;
            if (kind > WindowKind.Resizable && id != INativeApi.DesktopBadge)
                return Status.MissingRights;
            if (kind > WindowKind.Popup)
                return Status.InvalidArgument;
            if (app.Windows.Count == MaxAppWindows || _count == MaxWindows)
                return Status.QuotaExceeded;
            window = ++app.LastWindow;
            app.Windows.Add(new Window(window, ++_numbers, app, title, kind, changed));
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
            if (found.Frame != null)
                found.Frame.Title = title;
            FrameChanged(found);
            return Status.Ok;
        }

        public Status Move(ulong id, ulong window, int x, int y)
        {
            var status = Find(id, window, out var found);
            if (found == null)
                return status;
            if (found.Surface == null)
                return Status.WouldBlock;
            if (found.Kind is WindowKind.Background or WindowKind.Bar)
                return Status.InvalidArgument;
            if (found.IsMaximized)
                return Status.Ok;
            Place(found, (long)x - found.Frame!.Left, (long)y - found.Frame.Top);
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

            var frame = found.Frame!;
            var before = found.Surface.Area;
            frame.Show(picture, (int)width, (int)height);
            if (_compositor.Replace(found.Surface, frame, frame.Width, frame.Height))
            {
                if (found.Kind == WindowKind.Bar)
                    _barHeight = (int)height;
                Place(found, found.KeepsRight ? before.Right - frame.Width : before.Left, found.KeepsBottom ? before.Bottom - frame.Height : before.Top);
                MovedUnderPointer();
            }
            else if (areas.Length == 0)
            {
                _compositor.Changed(found.Surface, new Area(frame.Left, frame.Top, frame.Left + (int)width, frame.Top + (int)height));
            }

            for (var i = 0; i < areas.Length; i += IAppDisplay.AreaBytes)
            {
                var left = frame.Left + Number(areas, i);
                var top = frame.Top + Number(areas, i + 2);
                _compositor.Changed(found.Surface, new Area(left, top, left + Number(areas, i + 4), top + Number(areas, i + 6)));
            }

            return Status.Ok;
        }

        public Status NextEvent(ulong id, ulong window, out WindowEvent value)
        {
            value = default;
            var status = Find(id, window, out var found);
            if (found == null)
                return status;
            if (!found.Events.TryTake(out value))
            {
                // Not one of the ring's, where the oldest are lost: an animation would stop for good.
                var isShown = found.IsShown;
                found.IsShown = false;
                value.Kind = isShown ? WindowEventKind.Shown : WindowEventKind.None;
                return isShown ? Status.Ok : Status.WouldBlock;
            }

            if (value.Kind == WindowEventKind.CloseWanted)
                found.SweepsDeaf = -1;
            return Status.Ok;
        }

        /// <summary>A key; whether it is one to give to the console.</summary>
        public bool Key(InputEventKind kind, KeyCode code, Modifiers modifiers, char character)
        {
            var key = (int)code;
            _lock.Touch();
            if (KeyForCover(kind, code, character))
                return false;
            if (!_isCovered && IsForDesktop(kind, code, modifiers))
            {
                _presses++;
                return false;
            }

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

            var target = _isCovered ? null : _focus;
            // What is typed on the desktop is for nobody.
            if (target == null)
                return (_isCovered || !_hasDesktop) && kind != InputEventKind.KeyUp && character != '\0';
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
            _lock.Touch();
            if (button == LeftButton && _cover != null)
            {
                _cover.Press(_x, _y, isDown);
                CoverUsed();
            }

            if (isDown)
                _presses++;
            // The first one that is pressed says where all go until none is held.
            if (isDown && !_isGrabbed)
            {
                _isGrabbed = true;
                var window = WindowUnderPointer(out var part);
                _grabbed = part == FramePart.Content ? window : null;
                if (!_isCovered)
                {
                    EndSwitch();
                    if (window != null)
                        Raise(window);
                    // A click on the bar is about another window, which should not lose the keys for it.
                    if (window?.Kind != WindowKind.Bar)
                        SetFocus(window?.Kind == WindowKind.Background ? null : window);
                    if (window != null && part != FramePart.Content && button == LeftButton)
                        Pull(window, part);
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
            LetGo();
            MovedUnderPointer();
        }

        public void Wheel(int dx, int dy, Modifiers modifiers)
        {
            var target = _isGrabbed ? _grabbed : ContentUnderPointer();
            if (target != null)
                Tell(target, new WindowEvent { Kind = WindowEventKind.Wheel, Modifiers = modifiers, X = dx, Y = dy });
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
            if (_expected == window)
                _expected = null;
            if (_under == window)
                _under = null;
            if (_grabbed == window)
                _grabbed = null;
            if (_pulled == window)
                _pulled = null;
            if (_switching != null && _switching.Contains(window))
                _switching = null;
            if (window.Kind == WindowKind.Bar)
                _barHeight = 0;
            // The keys go to another window of the same app, as after a dialogue, or to the console. Not to whichever window is next: nobody chose that one.
            if (_focus == window)
            {
                _focus = null;
                ForgetKeys();
                for (var i = window.App.Windows.Count - 1; i >= 0 && _focus == null && !_isCovered; i--)
                {
                    if (window.App.Windows[i].Surface != null && !window.App.Windows[i].IsMinimized && window.App.Windows[i].Kind is not (WindowKind.Background or WindowKind.Bar))
                        SetFocus(window.App.Windows[i]);
                }

                // But whoever had a file picked goes on where they were (#186).
                if (_focus == null && !_isCovered && window.OpenedOver is { IsMinimized: false } before && before.App.Windows.Contains(before))
                    SetFocus(before);
            }

            window.Buffer?.Close();
            // Whoever still has it hears that it is gone when it asks what happened.
            window.Changed.Signal(IAppDisplay.EventBit);
            window.Changed.Close();
            TellDesktop(IDisplay.WindowsBit);
            MovedUnderPointer();
        }

        private void Show(Window window, WindowPicture picture, int width, int height)
        {
            var frame = new Frame(window.App.Name, picture, width, height, !window.HasFrame, window.Kind == WindowKind.Resizable) { Title = window.Title };
            var surface = new Surface(frame, 0, 0, frame.Width, frame.Height, true) { Tag = window };
            window.Frame = frame;
            window.Surface = surface;
            window.WantedWidth = width;
            window.WantedHeight = height;
            var isExpected = window.HasFrame && _presses == window.App.OpenedAt;
            var takesFocus = !_isCovered && (window.Kind == WindowKind.Popup || isExpected || (window.HasFrame && _focus != null && _focus.App == window.App));
            if (_isCovered && isExpected && _focus == null)
                _expected = window;
            if (window.App.Id == INativeApi.PickerBadge)
            {
                // Not over what somebody types elsewhere, however new it is.
                takesFocus = !_isCovered && _dialogFor != 0 && _focus?.App.Id == _dialogFor;
                window.OpenedOver = takesFocus ? _focus : null;
                _dialogFor = 0;
            }

            _compositor.Add(surface);
            if (window.HasFrame)
            {
                var step = _opened++ % CascadeLength * CascadeStep + CascadeStep;
                Place(window, step - frame.Left, step - frame.Top);
            }
            else if (window.Kind == WindowKind.Bar)
            {
                _barHeight = height;
                Place(window, 0, 0);
            }
            else if (window.Kind == WindowKind.Popup)
            {
                Place(window, 0, _height - _barHeight - height);
            }

            Raise(window);
            if (takesFocus)
                SetFocus(window);
            else if (_focus != null)
                Raise(_focus);
            TellDesktop(IDisplay.WindowsBit);
            MovedUnderPointer();
        }

        // Of all there is above each: a trusted prompt, the popups of the desktop, its bar, the windows, its background.
        private void Raise(Window window)
        {
            if (window.Surface == null)
                return;
            if (window.Kind == WindowKind.Background)
            {
                _compositor.Lower(window.Surface);
                return;
            }

            _compositor.Raise(window.Surface);
            var desktop = Find(INativeApi.DesktopBadge);
            for (var kind = WindowKind.Bar; desktop != null && kind > window.Kind && kind <= WindowKind.Popup; kind++)
                RaiseAll(desktop, kind);
            if (desktop != null && window.HasFrame)
                RaiseAll(desktop, WindowKind.Popup);
            RaiseCover();
        }

        private void RaiseAll(AppWindows app, WindowKind kind)
        {
            foreach (var window in app.Windows)
            {
                if (window.Kind == kind && window.Surface != null)
                    _compositor.Raise(window.Surface);
            }
        }

        // The corner of its frame, as near as leaves enough of it to take hold of.
        private void Place(Window window, long x, long y)
        {
            var surface = window.Surface!;
            if (window.Kind == WindowKind.Bar)
                _compositor.Move(surface, 0, _height - surface.Area.Height);
            else if (window.IsMaximized)
                _compositor.Move(surface, -Frame.EdgeWidth, 0);
            else if (window.Kind != WindowKind.Background)
                _compositor.Move(surface, Within(x, StaysVisible - surface.Area.Width, _width - StaysVisible), Within(y, 0, _height - _barHeight - StaysVisible));
        }

        private void SetFocus(Window? window)
        {
            if (window != null && _switching == null)
                window.LastUsed = ++_uses;
            if (_focus == window)
                return;
            ForgetKeys();
            if (_focus != null)
            {
                Tell(_focus, new WindowEvent { Kind = WindowEventKind.FocusLost });
                SetActive(_focus, false);
            }

            _focus = window;
            if (window != null)
            {
                Tell(window, new WindowEvent { Kind = WindowEventKind.FocusGained });
                SetActive(window, true);
            }

            TellDesktop(IDisplay.WindowsBit);
        }

        private void SetActive(Window window, bool isActive)
        {
            if (window.Frame == null)
                return;
            window.Frame.IsActive = isActive;
            FrameChanged(window);
        }

        private void FrameChanged(Window window)
        {
            if (window.Surface == null || !window.HasFrame)
                return;
            var frame = window.Frame!;
            _compositor.Changed(window.Surface, new Area(0, 0, frame.Width, frame.Top));
            _compositor.Changed(window.Surface, new Area(0, frame.Top, frame.Left, frame.Height));
            _compositor.Changed(window.Surface, new Area(frame.Width - frame.Left, frame.Top, frame.Width, frame.Height));
            _compositor.Changed(window.Surface, new Area(0, frame.Height - frame.Left, frame.Width, frame.Height));
            TellDesktop(IDisplay.WindowsBit);
        }

        private Window? WithNumber(ulong number)
        {
            foreach (var app in _apps)
            {
                foreach (var window in app.Windows)
                {
                    if (window.Number == number && window.HasFrame && window.Surface != null)
                        return window;
                }
            }

            return null;
        }

        private void TellDesktop(ulong bits)
        {
            if (_desktop.IsValid)
                _desktop.Signal(bits);
        }

        private void EndDesktop()
        {
            _desktop.Close();
            _desktop = default;
            if (Find(INativeApi.DesktopBadge) is { } app)
                End(app);
        }

        // Init starts it again. When that does not help either, somebody has to be able to type.
        private void SweepDesktop()
        {
            if (!_hasDesktop)
                return;
            if (_desktop.IsValid && _desktop.Signal(0) != Status.Ok)
                EndDesktop();
            if (_desktop.IsValid || ++_sweepsLost < LostSweeps)
                return;
            _hasDesktop = false;
            PlaceConsole();
        }

        private void ForgetKeys() => Array.Clear(_isDown, 0, _isDown.Length);

        private Window? WindowUnderPointer(out FramePart part)
        {
            part = FramePart.Content;
            var surface = _hasPointer ? _compositor.At(_x, _y) : null;
            if (surface?.Tag is not Window window)
                return null;
            part = window.Frame!.At(_x - surface.Area.Left, _y - surface.Area.Top);
            return window;
        }

        private Window? ContentUnderPointer()
        {
            var window = WindowUnderPointer(out var part);
            return part == FramePart.Content ? window : null;
        }

        private void PointerTo(long x, long y, Modifiers modifiers)
        {
            _hasPointer = true;
            _lock.Touch();
            _x = Within(x, 0, _width - 1);
            _y = Within(y, 0, _height - 1);
            _compositor.SetPointer(_picture, new Area(_x, _y, _x + PointerPicture.Width, _y + PointerPicture.Height));
            if (_pulled != null)
                PullTo();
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
            var under = ContentUnderPointer();
            if (_under != null && _under != under)
                Tell(_under, new WindowEvent { Kind = WindowEventKind.PointerLeft });
            _under = under;
        }

        private WindowEvent AtPointer(Window window, WindowEventKind kind, Modifiers modifiers, byte button) => new WindowEvent
        {
            Kind = kind, Modifiers = modifiers, X = _x - window.Surface!.Area.Left - window.Frame!.Left, Y = _y - window.Surface.Area.Top - window.Frame.Top, Button = button,
        };

        private static void Tell(Window window, in WindowEvent value)
        {
            window.Events.Add(value);
            window.Changed.Signal(IAppDisplay.EventBit);
        }

        private static int Within(long value, int least, int most) => value > most ? most : value < least ? least : (int)value;
    }
}
