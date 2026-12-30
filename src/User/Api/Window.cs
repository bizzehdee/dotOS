using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>A key that went down in a <see cref="Window"/>, is held there, or came up.</summary>
    public readonly struct KeyInput
    {
        internal KeyInput(KeyCode code, Modifiers modifiers, char character, bool isRepeat)
        {
            Code = code;
            Modifiers = modifiers;
            Character = character;
            IsRepeat = isRepeat;
        }

        public KeyCode Code { get; }

        public Modifiers Modifiers { get; }

        /// <summary>What it types; 0 for nothing.</summary>
        public char Character { get; }

        /// <summary>It was down already.</summary>
        public bool IsRepeat { get; }
    }

    /// <summary>Where the pointer is, from the window's corner, and for a button which one: 0 is the left one.</summary>
    public readonly struct PointerInput
    {
        internal PointerInput(int x, int y, byte button, Modifiers modifiers)
        {
            X = x;
            Y = y;
            Button = button;
            Modifiers = modifiers;
        }

        public int X { get; }

        public int Y { get; }

        public byte Button { get; }

        public Modifiers Modifiers { get; }
    }

    /// <summary>The person wants a window closed. It closes unless somebody calls <see cref="Cancel"/>.</summary>
    public sealed class CloseRequest
    {
        internal bool IsCancelled { get; private set; }

        public void Cancel() => IsCancelled = true;
    }

    /// <summary>
    /// A window (#95), which raises its events while <see cref="App.Run"/> runs. The app draws into <see cref="Pixels"/> and calls <see cref="Show()"/> with what it changed. When the
    /// Display subsystem is started again the window comes back by itself with the last picture. For the app's thread.
    /// </summary>
    public sealed class Window
    {
        private const ulong RetryNanoseconds = 250_000_000;
        private const int MostRetries = 40;                 // for what may pass and may not: 10 s

        private readonly EventLoop _loop;
        private readonly WindowKind _kind;
        private IAppDisplay _display;
        private string _title;
        private ulong _id;
        private PageBuffer _spare;                  // what Display gave back
        private int _spareLeft;                     // what is older there than in the picture before this one
        private int _spareTop;
        private int _spareRight;
        private int _spareBottom;
        private bool _isSeen;                       // it has had a picture
        private bool _isLost;                       // Display does not have it, and it is tried again
        private int _tries;
        private AppTimer _retry;

        private Window(EventLoop loop, string title, int width, int height, WindowKind kind)
        {
            _loop = loop;
            _title = title;
            _kind = kind;
            Resize(width, height);
        }

        /// <summary>Also for a key that is held.</summary>
        public event Action<KeyInput> KeyDown;

        /// <summary>Not for a key that was held when the window lost the keys.</summary>
        public event Action<KeyInput> KeyUp;

        /// <summary>Also outside the window while a button that was pressed in it is held.</summary>
        public event Action<PointerInput> PointerMoved;

        public event Action PointerLeft;

        public event Action<PointerInput> ButtonDown;

        public event Action<PointerInput> ButtonUp;

        /// <summary>Steps to the right, and towards the person.</summary>
        public event Action<int, int> WheelTurned;

        /// <summary>Whether the keys come here from now on.</summary>
        public event Action<bool> FocusChanged;

        /// <summary>The person wants this width and height. Answer with <see cref="Resize"/> to that, or to the nearest that you can, and draw. Only for <see cref="WindowKind.Resizable"/>.</summary>
        public event Action<int, int> ResizeRequested;

        public event Action<CloseRequest> CloseRequested;

        /// <summary>The last picture is on the screen: the time to draw the next one of an animation.</summary>
        public event Action Shown;

        /// <summary>After the events of a moment, once for all of them: what they changed can be drawn here.</summary>
        public event Action Painting;

        /// <summary>Display was started again, and the window is back.</summary>
        public event Action Restored;

        /// <summary>It is closed, by the app or because it was lost (<see cref="Failure"/>).</summary>
        public event Action Closed;

        public bool IsClosed { get; private set; }

        /// <summary>Why it was lost, as when the owner took the permission away; Ok otherwise.</summary>
        public Status Failure { get; private set; }

        public int Width { get; private set; }

        public int Height { get; private set; }

        /// <summary>The picture, row by row, 0xRRGGBB. Another array after <see cref="Resize"/>.</summary>
        public uint[] Pixels { get; private set; }

        /// <summary>
        /// A window, which is seen from the first <see cref="Show"/> on. <see cref="Status.NotFound"/> unless the manifest's <c>services</c> have <c>windows</c>, and on a
        /// machine without a screen; <see cref="Status.InvalidArgument"/> for one that is larger than the screen, unless it is resizable: then it gets the screen's
        /// size, and <see cref="Width"/> and <see cref="Height"/> say so.
        /// </summary>
        /// <param name="kind">With <see cref="WindowKind.Resizable"/> the app has to answer <see cref="ResizeRequested"/>.</param>
        public static Status Open(string title, int width, int height, out Window window, WindowKind kind = WindowKind.Fixed)
        {
            window = null;
            if (width <= 0 || height <= 0 || title == null)
                return Status.InvalidArgument;
            var loop = AppPlatform.Loop;
            IAppDisplay lost = null;
            var status = Status.PeerDied;
            // The session of the windows before this one may be of a Display that has ended.
            for (var i = 0; i < 2 && status == Status.PeerDied; i++)
            {
                AppDisplayProxy display = null;
                Notification changed = default;
                status = FileCalls.UntilNotBusy(() => loop.Connect(lost, out display, out changed));
                if (status != Status.Ok)
                    return status;
                status = Fit(display, kind, ref width, ref height);
                if (status == Status.Ok)
                {
                    var made = new Window(loop, title, width, height, kind);
                    status = made.OpenAt(display, changed);
                    window = status == Status.Ok ? made : null;
                }

                changed.Close();
                lost = display;
            }

            if (window != null)
                loop.Add(window);
            return status;
        }

        private static Status Fit(IAppDisplay display, WindowKind kind, ref int width, ref int height)
        {
            var status = display.ScreenSize(out var most, out var highest);
            if (status != Status.Ok || (width <= most && height <= highest))
                return status;
            if (kind != WindowKind.Resizable)
                return Status.InvalidArgument;
            width = (int)Math.Min((uint)width, most);
            height = (int)Math.Min((uint)height, highest);
            return Status.Ok;
        }

        /// <summary>Another size with the next <see cref="Show"/>, which has to be of all of it: the picture begins black.</summary>
        public void Resize(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = new uint[width * height];
            _spare?.Close();
            _spare = null;
        }

        public Status Show() => Show(0, 0, Width, Height);

        /// <summary>Puts the picture on the screen, of which this part is another than the last time. While Display starts again this is Ok, and the picture comes later.</summary>
        public Status Show(int left, int top, int width, int height)
        {
            if (IsClosed)
                return Status.PeerDied;
            var right = Math.Min(Width, left + width);
            var bottom = Math.Min(Height, top + height);
            left = Math.Max(0, left);
            top = Math.Max(0, top);
            if (right <= left || bottom <= top)
                return Status.Ok;
            _isSeen = true;
            if (_isLost)
            {
                Restore();
                return Failure;
            }

            var status = Present(left, top, right, bottom);
            if (!IsLoss(status))
                return status;
            Lose();
            return Failure;
        }

        /// <summary>
        /// Asks the person for a file or folder outside the app's own directory (#186), as <see cref="NativeApi.PickFile"/>, and returns at once. One at a time for the app.
        /// </summary>
        /// <param name="picked">Called with a session for <see cref="OpenedFile.From"/> or <see cref="OpenedDirectory"/>, and its name; with an invalid one when the person
        /// picked nothing.</param>
        public Status PickFile(PickKind kind, string name, Action<Endpoint, string> picked) => _loop.Pick(kind, name, picked);

        public Status Move(int x, int y) => _isLost ? Status.PeerDied : _display.Move(_id, x, y);

        public Status SetTitle(string title)
        {
            var status = _isLost ? Status.PeerDied : _display.SetTitle(_id, title);
            if (status is Status.Ok or Status.PeerDied)
                _title = title;                     // for the next Display
            return status;
        }

        public void Close()
        {
            if (IsClosed)
                return;
            if (!_isLost)
                _display.Close(_id);
            End(Status.Ok);
        }

        /// <summary>The session that all windows share was closed for another one: this must not be asked through it any more.</summary>
        internal void LoseSession()
        {
            _isLost = true;
            _tries = 0;
        }

        /// <summary>Raises the events for all that happened.</summary>
        internal void TakeEvents()
        {
            Restore();
            while (!IsClosed && !_isLost)
            {
                var status = _display.NextEvent(_id, out var kind, out var code, out var modifiers, out var character, out var x, out var y, out var button);
                if (status == Status.WouldBlock)
                    return;
                if (IsLoss(status))
                    Lose();
                else if (status != Status.Ok)
                    End(status);
                else
                    Raise(kind, new KeyInput(code, modifiers, character, kind == WindowEventKind.KeyRepeat), new PointerInput(x, y, button, modifiers));
            }
        }

        internal void Paint()
        {
            if (!IsClosed)
                Painting?.Invoke();
        }

        private void Raise(WindowEventKind kind, KeyInput key, PointerInput pointer)
        {
            switch (kind)
            {
                case WindowEventKind.KeyDown:
                case WindowEventKind.KeyRepeat:
                    KeyDown?.Invoke(key);
                    break;
                case WindowEventKind.KeyUp:
                    KeyUp?.Invoke(key);
                    break;
                case WindowEventKind.PointerMove:
                    PointerMoved?.Invoke(pointer);
                    break;
                case WindowEventKind.PointerLeft:
                    PointerLeft?.Invoke();
                    break;
                case WindowEventKind.ButtonDown:
                    ButtonDown?.Invoke(pointer);
                    break;
                case WindowEventKind.ButtonUp:
                    ButtonUp?.Invoke(pointer);
                    break;
                case WindowEventKind.Wheel:
                    WheelTurned?.Invoke(pointer.X, pointer.Y);
                    break;
                case WindowEventKind.FocusGained:
                    FocusChanged?.Invoke(true);
                    break;
                case WindowEventKind.FocusLost:
                    FocusChanged?.Invoke(false);
                    break;
                case WindowEventKind.ResizeWanted:
                    ResizeRequested?.Invoke(pointer.X, pointer.Y);
                    break;
                case WindowEventKind.Shown:
                    Shown?.Invoke();
                    break;
                case WindowEventKind.CloseWanted:
                    var request = new CloseRequest();
                    CloseRequested?.Invoke(request);
                    if (!request.IsCancelled)
                        Close();
                    break;
            }
        }

        // Display does not know it any more: it was started again, or has another screen.
        private static bool IsLoss(Status status) => status is Status.PeerDied or Status.NotFound;

        private void Lose()
        {
            LoseSession();
            Restore();
        }

        // Nothing unless it is lost.
        private void Restore()
        {
            if (IsClosed || !_isLost)
                return;
            _spare?.Close();
            _spare = null;
            var status = _loop.Connect(_display, out var display, out var changed);
            if (status == Status.Ok)
            {
                status = OpenAt(display, changed);
                changed.Close();
            }

            if (status == Status.Ok && _isSeen)
                status = Present(0, 0, Width, Height);
            if (status == Status.Ok)
            {
                _isLost = false;
                _loop.Post(() => Restored?.Invoke());
            }
            else if (status == Status.WouldBlock || (IsLoss(status) && _tries++ < MostRetries))
            {
                // Not there yet. Without a screen that can take as long as it likes.
                _retry?.Cancel();
                _retry = _loop.AddTimer(RetryNanoseconds, 0, Restore);
            }
            else
            {
                End(status);
            }
        }

        private void End(Status failure)
        {
            IsClosed = true;
            Failure = failure;
            _spare?.Close();
            _spare = null;
            _loop.Remove(this, failure);
            Closed?.Invoke();
        }

        private Status OpenAt(IAppDisplay display, Notification changed)
        {
            _display = display;
            return display.Open(_title, _kind, changed, out _id);
        }

        private Status Present(int left, int top, int right, int bottom)
        {
            var buffer = _spare;
            _spare = null;
            var status = Status.Ok;
            if (buffer == null)
            {
                buffer = PageBuffer.Allocate((int)(((long)Width * Height * IAppDisplay.BytesPerPixel + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes), out status);
                if (buffer == null)
                    return status;
                Copy(buffer, 0, 0, Width, Height);
            }
            else
            {
                Copy(buffer, Math.Min(left, _spareLeft), Math.Min(top, _spareTop), Math.Max(right, _spareRight), Math.Max(bottom, _spareBottom));
            }

            var area = new byte[IAppDisplay.AreaBytes];
            Put(area, 0, left);
            Put(area, 2, top);
            Put(area, 4, right - left);
            Put(area, 6, bottom - top);
            var memory = buffer.Detach();
            status = _display.Present(_id, memory, (uint)Width, (uint)Height, area, out var replaced);
            // Moved to Display unless the call never got there.
            if (status != Status.Ok)
                memory.Close();
            if (!replaced.IsValid)
                return status;
            if (status == Status.Ok)
                _spare = PageBuffer.Open(replaced, out _);
            if (_spare == null)
                replaced.Close();
            _spareLeft = left;
            _spareTop = top;
            _spareRight = right;
            _spareBottom = bottom;
            return status;
        }

        private void Copy(PageBuffer buffer, int left, int top, int right, int bottom)
        {
            for (var y = top; y < bottom; y++)
                buffer.Write((y * Width + left) * IAppDisplay.BytesPerPixel, new ReadOnlySpan<uint>(Pixels).Slice(y * Width + left, right - left));
        }

        private static void Put(byte[] bytes, int at, int value)
        {
            bytes[at] = (byte)value;
            bytes[at + 1] = (byte)(value >> 8);
        }
    }
}
