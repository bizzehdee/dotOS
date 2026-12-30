using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Api
{
    /// <summary>What happened to a <see cref="Window"/> (#95).</summary>
    public struct WindowInput
    {
        public WindowEventKind Kind;
        public KeyCode Code;
        public Modifiers Modifiers;

        /// <summary>What the key types; 0 for none.</summary>
        public char Character;
        public int X;
        public int Y;
        public byte Button;
    }

    /// <summary>
    /// A window (#95). The app draws into <see cref="Pixels"/> and calls <see cref="Show"/> with what it changed. It outlives a Display subsystem that was started again: the
    /// next call that needs one opens it anew with the last picture. For one thread at a time, but for <see cref="Wait"/>.
    /// </summary>
    public sealed class Window
    {
        private readonly WindowKind _kind;
        private Notification _changed;
        private bool _isShared;                     // the notification is the caller's
        private IAppDisplay _display;
        private string _title;
        private ulong _id;
        private PageBuffer _spare;                  // what Display gave back
        private int _spareLeft;                     // what is older there than in the picture before this one
        private int _spareTop;
        private int _spareRight;
        private int _spareBottom;

        private Window(string title, int width, int height, WindowKind kind)
        {
            _title = title;
            _kind = kind;
            Resize(width, height);
        }

        public int Width { get; private set; }

        public int Height { get; private set; }

        /// <summary>The picture, row by row, 0xRRGGBB. Another array after <see cref="Resize"/>.</summary>
        public uint[] Pixels { get; private set; }

        /// <summary>
        /// A window, which is seen from the first <see cref="Show"/> on. <see cref="Status.NotFound"/> unless the manifest's <c>services</c> have <c>windows</c>, and on a
        /// machine without a screen; <see cref="Status.InvalidArgument"/> for one that is larger than the screen, unless it is resizable: then it gets the screen's
        /// size, and <see cref="Width"/> and <see cref="Height"/> say so.
        /// </summary>
        /// <param name="kind">With <see cref="WindowKind.Resizable"/> the app has to answer <see cref="WindowEventKind.ResizeWanted"/> with <see cref="Resize"/>.</param>
        /// <param name="changed">For an app that waits for several windows at once: the notification that all of them signal, which stays the caller's.</param>
        public static Status Open(string title, int width, int height, out Window window, WindowKind kind = WindowKind.Fixed, Notification changed = default)
        {
            window = null;
            if (width <= 0 || height <= 0 || title == null)
                return Status.InvalidArgument;
            var status = NativeApi.Windows(out var display);
            if (status == Status.Ok)
                status = Fit(display, kind, ref width, ref height);
            if (status != Status.Ok)
                return status;
            var made = new Window(title, width, height, kind) { _changed = changed, _isShared = changed.IsValid };
            if (!made._isShared)
                made._changed = Notification.Create(out status);
            if (status != Status.Ok)
                return status;
            status = made.Connect(display);
            if (status == Status.Ok)
                window = made;
            else if (!made._isShared)
                made._changed.Close();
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

        /// <summary>Puts the picture on the screen, of which this part is another than the last time.</summary>
        public Status Show(int left, int top, int width, int height)
        {
            var right = Math.Min(Width, left + width);
            var bottom = Math.Min(Height, top + height);
            left = Math.Max(0, left);
            top = Math.Max(0, top);
            if (right <= left || bottom <= top)
                return Status.Ok;
            var status = Present(left, top, right, bottom);
            if (status != Status.PeerDied)
                return status;
            status = Reopen();
            return status == Status.Ok ? Present(0, 0, Width, Height) : status;
        }

        /// <summary>The oldest thing that happened and was not asked for; <see cref="Status.WouldBlock"/> when there is none.</summary>
        public Status Next(out WindowInput input)
        {
            input = default;
            var status = _display.NextEvent(_id, out input.Kind, out input.Code, out input.Modifiers, out input.Character, out input.X, out input.Y, out input.Button);
            if (status != Status.PeerDied)
                return status;
            // The picture comes back by itself.
            status = Reopen();
            if (status == Status.Ok)
                status = Present(0, 0, Width, Height);
            return status == Status.Ok ? Status.WouldBlock : status;
        }

        /// <summary>
        /// Until something happens (<see cref="IAppDisplay.EventBit"/>) or the last picture is on the screen (<see cref="IAppDisplay.ShownBit"/>), or for so long. Whoever
        /// waits for ever does not hear of a Display that was started again: wait a second at a time, and then ask <see cref="Next"/>.
        /// </summary>
        public Status Wait(ulong nanoseconds, out ulong bits) => _changed.Wait(nanoseconds, out bits);

        /// <summary>As <see cref="NativeApi.PickFile"/> (#186): <see cref="Wait"/> ends when there is an answer.</summary>
        public Status PickFile(PickKind kind, string name) => NativeApi.PickFile(kind, name, _changed);

        public Status Move(int x, int y) => _display.Move(_id, x, y);

        public Status SetTitle(string title)
        {
            var status = _display.SetTitle(_id, title);
            if (status is Status.Ok or Status.PeerDied)
                _title = title;                     // for the next Display
            return status;
        }

        public void Close()
        {
            _display.Close(_id);
            if (!_isShared)
                _changed.Close();
            _spare?.Close();
            _spare = null;
        }

        private Status Reopen()
        {
            _spare?.Close();
            _spare = null;
            var status = NativeApi.Windows(out var display);
            return status == Status.Ok ? Connect(display) : status;
        }

        private Status Connect(IAppDisplay display)
        {
            var signaller = _changed.ForSignalling(out var status);
            if (status != Status.Ok)
                return status;
            status = display.Open(_title, _kind, signaller, out _id);
            signaller.Close();
            _display = display;
            return status;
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
