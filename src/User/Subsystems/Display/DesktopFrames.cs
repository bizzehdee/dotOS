#nullable enable
using System.Collections.Generic;
using DotOS.Interfaces;

namespace DotOS.DisplaySubsystem
{
    /// <summary>What a person does with the frames of windows (#97), and with the keys that no app gets.</summary>
    internal sealed partial class Desktop
    {
        private const int LeastWidth = 120;                 // that a window can be pulled to
        private const int LeastHeight = 48;
        private const int KeyStep = 32;                     // by which one press of an arrow moves or resizes

        private FramePart _part;
        private Area _pulledFrom;
        private int _pulledX;
        private int _pulledY;
        private int _switchedTo;
        private bool _isSwitchedMinimized;                  // the one that is shown now was

        private void Pull(Window window, FramePart part)
        {
            _pulled = window;
            _part = part;
            _pulledFrom = window.Surface!.Area;
            _pulledX = _x;
            _pulledY = _y;
        }

        private void PullTo()
        {
            var window = _pulled!;
            var dx = _x - _pulledX;
            var dy = _y - _pulledY;
            if (window.IsMaximized || (dx == 0 && dy == 0))
                return;
            if (_part == FramePart.Title)
            {
                Place(window, _pulledFrom.Left + dx, _pulledFrom.Top + dy);
                return;
            }

            if ((_part & FramePart.Edges) == 0)
                return;
            window.KeepsRight = (_part & FramePart.Left) != 0;
            window.KeepsBottom = (_part & FramePart.Top) != 0;
            var frame = window.Frame!;
            var width = _pulledFrom.Width - 2 * frame.Left + (window.KeepsRight ? -dx : (_part & FramePart.Right) != 0 ? dx : 0);
            var height = _pulledFrom.Height - frame.Top - frame.Left + (window.KeepsBottom ? -dy : (_part & FramePart.Bottom) != 0 ? dy : 0);
            Want(window, Within(width, LeastWidth, _width), Within(height, LeastHeight, _height - _barHeight - frame.Top));
        }

        // A button of a frame counts when it is let go over it.
        private void LetGo()
        {
            var window = _pulled;
            _pulled = null;
            if (window == null || WindowUnderPointer(out var part) != window || part != _part)
                return;
            switch (part)
            {
                case FramePart.Close:
                    AskToClose(window);
                    break;
                case FramePart.Minimize:
                    Minimize(window);
                    break;
                case FramePart.Maximize:
                    ToggleMaximized(window);
                    break;
            }
        }

        private static void Want(Window window, int width, int height)
        {
            if (window.WantedWidth == width && window.WantedHeight == height)
                return;
            window.WantedWidth = width;
            window.WantedHeight = height;
            Tell(window, new WindowEvent { Kind = WindowEventKind.ResizeWanted, X = width, Y = height });
        }

        private void ToggleMaximized(Window window)
        {
            var frame = window.Frame!;
            window.KeepsRight = window.KeepsBottom = false;
            window.IsMaximized = !window.IsMaximized;
            if (window.IsMaximized)
            {
                var corner = window.Surface!.Area;
                window.Restored = new Area(corner.Left, corner.Top, corner.Left + frame.ContentWidth, corner.Top + frame.ContentHeight);
                Place(window, 0, 0);
                Want(window, _width, _height - _barHeight - frame.Top);
            }
            else
            {
                Place(window, window.Restored.Left, window.Restored.Top);
                Want(window, window.Restored.Width, window.Restored.Height);
            }

            TellDesktop(IDisplay.WindowsBit);
            MovedUnderPointer();
        }

        private void Minimize(Window window)
        {
            if (window.IsMinimized || !window.HasFrame || window.Surface == null)
                return;
            window.IsMinimized = true;
            _compositor.Remove(window.Surface);
            if (_grabbed == window)
                _grabbed = null;
            if (_pulled == window)
                _pulled = null;
            if (_focus == window)
                SetFocus(null);
            TellDesktop(IDisplay.WindowsBit);
            MovedUnderPointer();
        }

        private void Unminimize(Window window)
        {
            if (!window.IsMinimized)
                return;
            window.IsMinimized = false;
            _compositor.Add(window.Surface!);
            // Its size may be another by now, and so may the bar's.
            Place(window, window.Surface!.Area.Left, window.Surface.Area.Top);
            TellDesktop(IDisplay.WindowsBit);
        }

        // The app closes it. One that has not even looked since the last time is stopped, with all its windows.
        private void AskToClose(Window window)
        {
            if (window.SweepsDeaf >= DeafSweeps)
            {
                window.App.Life.Signal(IDisplay.StopBit);
                return;
            }

            if (window.SweepsDeaf >= 0)
                return;
            window.SweepsDeaf = 0;
            Tell(window, new WindowEvent { Kind = WindowEventKind.CloseWanted });
        }

        // The keys that no app gets.
        private bool IsForDesktop(InputEventKind kind, KeyCode code, Modifiers modifiers)
        {
            var isDown = kind != InputEventKind.KeyUp;
            if (code is KeyCode.LeftGui or KeyCode.RightGui && _hasDesktop)
            {
                if (kind == InputEventKind.KeyDown)
                    _isGuiAlone = true;
                if (!isDown && _isGuiAlone)
                    TellDesktop(IDisplay.LauncherBit);
                return true;
            }

            if (kind == InputEventKind.KeyDown)
                _isGuiAlone = false;
            if (_switching != null && (modifiers & Modifiers.Alt) == 0)
                EndSwitch();
            if ((modifiers & Modifiers.Gui) != 0 && code == KeyCode.L)
            {
                if (kind == InputEventKind.KeyDown)
                    LockScreen();
                return isDown;
            }

            if (_hasDesktop && (modifiers & Modifiers.Gui) != 0 && code is KeyCode.Left or KeyCode.Right or KeyCode.Up or KeyCode.Down)
            {
                if (isDown && _focus != null && _focus.HasFrame && _focus.Surface != null)
                    Arrow(_focus, code, modifiers, kind == InputEventKind.KeyDown);
                return isDown;
            }

            if (!isDown || (modifiers & (Modifiers.Alt | Modifiers.Control)) != Modifiers.Alt)
                return false;
            if (code == KeyCode.Tab)
            {
                Switch((modifiers & Modifiers.Shift) != 0);
                return true;
            }

            if (code != KeyCode.F4)
                return false;
            if (kind == InputEventKind.KeyDown && _focus != null && _focus.HasFrame)
                AskToClose(_focus);
            return true;
        }

        // What the mouse does with a frame, by keyboard.
        private void Arrow(Window window, KeyCode code, Modifiers modifiers, bool isFirst)
        {
            var dx = code == KeyCode.Left ? -KeyStep : code == KeyCode.Right ? KeyStep : 0;
            var dy = code == KeyCode.Up ? -KeyStep : code == KeyCode.Down ? KeyStep : 0;
            var frame = window.Frame!;
            var isResizable = window.Kind == WindowKind.Resizable;
            if ((modifiers & (Modifiers.Shift | Modifiers.Control)) != 0)
            {
                if (window.IsMaximized)
                    return;
                if ((modifiers & Modifiers.Shift) != 0)
                {
                    var corner = window.Surface!.Area;
                    Place(window, (long)corner.Left + dx, (long)corner.Top + dy);
                    MovedUnderPointer();
                }
                else if (isResizable)
                {
                    window.KeepsRight = window.KeepsBottom = false;
                    Want(window, Within(frame.ContentWidth + dx, LeastWidth, _width), Within(frame.ContentHeight + dy, LeastHeight, _height - _barHeight - frame.Top));
                }
            }
            else if (isFirst && dy != 0)
            {
                if (isResizable && window.IsMaximized == dy > 0)
                    ToggleMaximized(window);
                else if (dy > 0)
                    Minimize(window);
            }
        }

        // The windows in the order in which they were used last, however long Alt is held.
        private void Switch(bool isBack)
        {
            if (_switching == null)
            {
                var windows = new List<Window>();
                foreach (var app in _apps)
                {
                    foreach (var window in app.Windows)
                    {
                        if (!window.HasFrame || window.Surface == null)
                            continue;
                        var at = 0;
                        while (at < windows.Count && windows[at].LastUsed > window.LastUsed)
                            at++;
                        windows.Insert(at, window);
                    }
                }

                if (windows.Count == 0)
                    return;
                // Without a window that has the keys the first step is to the one that had them last.
                _switchedTo = _focus != null && windows[0] == _focus ? 0 : isBack ? 0 : -1;
                _isSwitchedMinimized = false;
                _switching = windows;
            }
            else if (_isSwitchedMinimized)
            {
                Minimize(_switching[_switchedTo]);
            }

            _switchedTo = (_switchedTo + (isBack ? _switching.Count - 1 : 1)) % _switching.Count;
            var next = _switching[_switchedTo];
            _isSwitchedMinimized = next.IsMinimized;
            Unminimize(next);
            Raise(next);
            SetFocus(next);
            MovedUnderPointer();
        }

        private void EndSwitch()
        {
            if (_switching == null)
                return;
            _switching = null;
            if (_focus != null)
                _focus.LastUsed = ++_uses;
        }
    }
}
