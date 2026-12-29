#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>The pixels of a surface: Display's own, or pages that an app gave.</summary>
    internal interface IPixels
    {
        /// <summary>Copies pixels of row <paramref name="y"/> from <paramref name="x"/> on, 0xAARRGGBB with the colours multiplied by the alpha. Always within the surface.</summary>
        void CopyRow(int x, int y, Span<uint> into);
    }

    /// <summary>Where the picture goes: the framebuffer.</summary>
    internal interface IScreen
    {
        int Width { get; }

        int Height { get; }

        /// <summary>Always within the screen.</summary>
        void WriteRow(int x, int y, ReadOnlySpan<uint> pixels);
    }

    /// <summary>Something on the screen, at a place in the order (#94).</summary>
    internal sealed class Surface
    {
        public Surface(IPixels pixels, int x, int y, int width, int height, bool isOpaque)
        {
            Pixels = pixels;
            Area = new Area(x, y, x + width, y + height);
            IsOpaque = isOpaque;
        }

        public IPixels Pixels { get; internal set; }

        /// <summary>Whose it is, for whoever made it.</summary>
        public object? Tag { get; set; }

        public Area Area { get; private set; }

        /// <summary>Its alpha is not looked at, and nothing below it is drawn.</summary>
        public bool IsOpaque { get; }

        internal void ResizeTo(int width, int height) => Area = new Area(Area.Left, Area.Top, Area.Left + width, Area.Top + height);

        internal void MoveTo(int x, int y) => Area = new Area(x, y, x + Area.Width, y + Area.Height);
    }

    /// <summary>
    /// Puts the surfaces together (#94, plan §10): only what changed, in a buffer in normal memory, and from there to the screen with the pointer laid over it. The screen
    /// is never read, as that is slow, and never has anything on it that is taken away again. For one thread at a time. Pure:
    /// tested on the host.
    /// </summary>
    internal sealed class Compositor
    {
        private IScreen _screen;
        private readonly Area _bounds;
        private readonly uint[] _back;
        private readonly uint[] _row;                       // on its way to the screen
        private readonly uint[] _source = new uint[256];    // of a surface that is not opaque
        private readonly Damage _damage;
        private readonly List<Surface> _surfaces = new List<Surface>();      // the lowest first
        private IPixels? _pointer;
        private Area _pointerArea;

        public Compositor(IScreen screen)
        {
            _screen = screen;
            _bounds = new Area(0, 0, screen.Width, screen.Height);
            _back = new uint[screen.Width * screen.Height];
            _row = new uint[screen.Width];
            _damage = new Damage(_bounds);
            _damage.Add(_bounds);
        }

        public bool HasDamage => _damage.Count != 0;

        /// <summary>Another screen of the same size, on which nothing is yet.</summary>
        public void Use(IScreen screen)
        {
            _screen = screen;
            _damage.Add(_bounds);
        }

        /// <summary>Puts it below all others.</summary>
        public void Lower(Surface surface)
        {
            if (!_surfaces.Remove(surface))
                return;
            _surfaces.Insert(0, surface);
            _damage.Add(surface.Area);
        }

        /// <summary>Puts it above all others.</summary>
        public void Add(Surface surface)
        {
            _surfaces.Add(surface);
            _damage.Add(surface.Area);
        }

        public void Remove(Surface surface)
        {
            if (!_surfaces.Remove(surface))
                return;
            _damage.Add(surface.Area);
        }

        public void Raise(Surface surface)
        {
            if (!_surfaces.Remove(surface))
                return;
            _surfaces.Add(surface);
            _damage.Add(surface.Area);
        }

        public void Move(Surface surface, int x, int y)
        {
            if (!_surfaces.Contains(surface))
                return;
            _damage.Add(surface.Area);
            surface.MoveTo(x, y);
            _damage.Add(surface.Area);
        }

        /// <summary>It has other pixels from now on. Whether its size is another too: then all of it is drawn again, and else only what <see cref="Changed"/> says.</summary>
        public bool Replace(Surface surface, IPixels pixels, int width, int height)
        {
            surface.Pixels = pixels;
            if (surface.Area.Width == width && surface.Area.Height == height)
                return false;
            var isThere = _surfaces.Contains(surface);
            if (isThere)
                _damage.Add(surface.Area);
            surface.ResizeTo(width, height);
            if (isThere)
                _damage.Add(surface.Area);
            return true;
        }

        /// <summary>Part of a surface has other pixels now.</summary>
        /// <param name="part">Within the surface, from its corner; what is outside does not count.</param>
        public void Changed(Surface surface, Area part)
        {
            if (!_surfaces.Contains(surface))
                return;
            var area = surface.Area;
            part = part.Intersect(new Area(0, 0, area.Width, area.Height));
            if (!part.IsEmpty)
                _damage.Add(new Area(area.Left + part.Left, area.Top + part.Top, area.Left + part.Right, area.Top + part.Bottom));
        }

        /// <summary>The highest surface at a place on the screen.</summary>
        public Surface? At(int x, int y)
        {
            for (var i = _surfaces.Count - 1; i >= 0; i--)
            {
                if (_surfaces[i].Area.Contains(x, y))
                    return _surfaces[i];
            }

            return null;
        }

        /// <summary>Where the pointer's picture is; null for no pointer.</summary>
        public void SetPointer(IPixels? pixels, Area area)
        {
            _damage.Add(_pointerArea);
            _pointer = pixels;
            _pointerArea = pixels == null ? default : area;
            _damage.Add(_pointerArea);
        }

        /// <summary>Brings the screen up to date.</summary>
        public void Draw()
        {
            for (var i = 0; i < _damage.Count; i++)
                Draw(_damage[i]);
            _damage.Clear();
        }

        private void Draw(Area area)
        {
            // What is below a surface that hides all of it does not matter.
            var first = _surfaces.Count - 1;
            while (first >= 0 && !(_surfaces[first].IsOpaque && _surfaces[first].Area.Contains(area)))
                first--;
            for (var y = area.Top; y < area.Bottom; y++)
            {
                var back = _back.AsSpan(y * _bounds.Width, _bounds.Width);
                if (first < 0)
                    back.Slice(area.Left, area.Width).Clear();
                for (var i = first < 0 ? 0 : first; i < _surfaces.Count; i++)
                    Lay(_surfaces[i].Pixels, _surfaces[i].Area, _surfaces[i].IsOpaque, area, y, back);
                var pointer = _pointerArea.Intersect(area);
                if (_pointer == null || pointer.IsEmpty || y < pointer.Top || y >= pointer.Bottom)
                {
                    _screen.WriteRow(area.Left, y, back.Slice(area.Left, area.Width));
                    continue;
                }

                // Not into the buffer: what is under the pointer is needed again when it goes.
                var row = _row.AsSpan();
                back.CopyTo(row);
                Lay(_pointer, _pointerArea, false, area, y, row);
                _screen.WriteRow(area.Left, y, row.Slice(area.Left, area.Width));
            }
        }

        // One row of a surface, as far as it is in the area.
        private void Lay(IPixels pixels, Area at, bool isOpaque, Area area, int y, Span<uint> onto)
        {
            var part = at.Intersect(area);
            if (part.IsEmpty || y < part.Top || y >= part.Bottom)
                return;
            var target = onto.Slice(part.Left, part.Width);
            if (isOpaque)
            {
                pixels.CopyRow(part.Left - at.Left, y - at.Top, target);
                return;
            }

            for (var done = 0; done < target.Length;)
            {
                var count = target.Length - done < _source.Length ? target.Length - done : _source.Length;
                var source = _source.AsSpan(0, count);
                pixels.CopyRow(part.Left - at.Left + done, y - at.Top, source);
                for (var i = 0; i < count; i++)
                    target[done + i] = Over(source[i], target[done + i]);
                done += count;
            }
        }

        /// <summary>A pixel whose colours are multiplied by its alpha, over another.</summary>
        internal static uint Over(uint top, uint below)
        {
            var alpha = top >> 24;
            if (alpha == 255)
                return top;
            if (alpha == 0)
                return below;
            // Two channels at a time. x * a / 255, rounded, is (x * a + 128 + (x * a + 128 >> 8)) >> 8.
            var rest = 255 - alpha;
            var even = (below & 0x00FF00FF) * rest + 0x00800080;
            even = (even + ((even >> 8) & 0x00FF00FF)) >> 8 & 0x00FF00FF;
            var odd = (below >> 8 & 0x00FF00FF) * rest + 0x00800080;
            odd = odd + ((odd >> 8) & 0x00FF00FF) & 0xFF00FF00;
            return Added(top & 0x00FF00FF, even) | Added(top >> 8 & 0x00FF00FF, odd >> 8) << 8;
        }

        // An app can say that a colour is more than its alpha: such a one is as bright as it gets, and does not run into the next.
        private static uint Added(uint a, uint b)
        {
            var sum = a + b;
            var over = sum & 0x01000100;
            return (sum | over - (over >> 8)) & 0x00FF00FF;
        }
    }
}
