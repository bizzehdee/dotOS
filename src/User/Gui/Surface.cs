using System;
using System.Collections.Generic;
using DotOS.Interfaces;

namespace DotOS.Gui
{
    /// <summary>
    /// A tree of widgets with a size: who has the focus and the pointer, what is open above the rest, and what has to be painted again. <see cref="GuiWindow"/> has one; a
    /// test can use one without a window.
    /// </summary>
    public sealed class Surface
    {
        private readonly List<Layer> _layers = new List<Layer>();
        private Widget _content;
        private Widget _held;                       // wants the pointer until the button is released
        private Rect _damage;
        private int _pointerX = -1;
        private int _pointerY = -1;
        private bool _isLayoutOld = true;
        private Theme _theme;

        public Surface(Theme theme, int width, int height)
        {
            _theme = theme;
            Resize(width, height);
        }

        public int Width { get; private set; }

        public int Height { get; private set; }

        /// <summary>What was cut or copied in it, for its widgets. No other app sees it, and it sees none of theirs.</summary>
        public string Clipboard { get; set; } = string.Empty;

        /// <summary>Who gets the keys; null for nobody.</summary>
        public Widget Focused { get; private set; }

        /// <summary>Another one can be set at any time.</summary>
        public Theme Theme
        {
            get => _theme;
            set
            {
                _theme = value;
                InvalidateLayout();
                DamageAll();
            }
        }

        /// <summary>What fills it.</summary>
        public Widget Content
        {
            get => _content;
            set
            {
                if (_content != null)
                {
                    Forget(_content);
                    _content.ShowOn(null);
                }

                _content = value;
                _content?.ShowOn(this);
                InvalidateLayout();
                DamageAll();
            }
        }

        /// <summary>Whether something is open above the content: a menu or a dialog.</summary>
        public bool HasOverlay => _layers.Count != 0;

        private Widget Top => _layers.Count == 0 ? _content : _layers[_layers.Count - 1].Widget;

        public void Resize(int width, int height)
        {
            Width = width;
            Height = height;
            InvalidateLayout();
            DamageAll();
        }

        /// <summary>Opens a widget over all of the content. It alone gets keys and the pointer until <see cref="Close"/>.</summary>
        public void Open(Widget overlay)
        {
            _layers.Add(new Layer(overlay, Focused));
            overlay.ShowOn(this);
            _held = null;
            Focus(null);
            InvalidateLayout();
        }

        /// <summary>Closes an overlay and those that opened above it. The focus goes back to where it was.</summary>
        public void Close(Widget overlay)
        {
            var at = _layers.FindIndex(layer => layer.Widget == overlay);
            if (at < 0)
                return;
            var before = _layers[at].FocusBefore;
            for (var i = _layers.Count - 1; i >= at; i--)
            {
                var widget = _layers[i].Widget;
                widget.Invalidate();
                Forget(widget);
                widget.ShowOn(null);
                _layers.RemoveAt(i);
            }

            Focus(before != null && before.Surface == this && before.CanBeUsed() ? before : null);
        }

        public void Focus(Widget widget)
        {
            if (Focused == widget)
                return;
            var before = Focused;
            Focused = widget;
            before?.FocusChanged();
            if (widget == null)
                return;
            widget.FocusChanged();
            Reveal(widget);
        }

        /// <summary>Asks whoever scrolls to show it.</summary>
        public void Reveal(Widget widget)
        {
            Layout();
            var area = widget.Bounds;
            for (var parent = widget.Parent; parent != null; parent = parent.Parent)
            {
                parent.Reveal(area);
                area = area.Offset(parent.Bounds.Left, parent.Bounds.Top);
            }
        }

        /// <summary>Whether anybody wanted it.</summary>
        public bool KeyDown(KeyPress key)
        {
            Layout();
            var top = Top;
            if (top == null)
                return false;
            if (Focused != null && !Focused.CanBeUsed())
                Focus(null);
            for (var widget = Focused ?? top; widget != null; widget = widget.Parent)
            {
                if (widget.KeyDown(key))
                    return true;
            }

            if (key.Code != KeyCode.Tab)
                return top.Shortcut(key);
            MoveFocus(key.Has(Modifiers.Shift));
            return true;
        }

        public void PointerDown(int x, int y, Modifiers modifiers = Modifiers.None)
        {
            Layout();
            var target = Top?.At(x, y);
            if (target == null || !target.CanBeUsed())
                return;
            for (var widget = target; widget != null; widget = widget.Parent)
            {
                if (!widget.CanFocus)
                    continue;
                Focus(widget);
                break;
            }

            // Scrolled there it may have moved, but it was meant where it was.
            var area = target.OnSurface();
            _held = target;
            if (!target.PointerDown(x - area.Left, y - area.Top, modifiers) && _held == target)
                _held = null;
        }

        public void PointerMove(int x, int y)
        {
            Layout();
            _pointerX = x;
            _pointerY = y;
            var target = _held ?? Top?.At(x, y);
            if (target == null || !target.CanBeUsed())
                return;
            var area = target.OnSurface();
            target.PointerMove(x - area.Left, y - area.Top);
        }

        public void PointerUp(int x, int y)
        {
            var target = _held;
            _held = null;
            if (target == null)
                return;
            var area = target.OnSurface();
            target.PointerUp(x - area.Left, y - area.Top);
        }

        /// <summary>Steps towards the user, where the pointer was last.</summary>
        public void Wheel(int steps)
        {
            Layout();
            for (var widget = Top?.At(_pointerX, _pointerY); widget != null; widget = widget.Parent)
            {
                if (widget.CanBeUsed() && widget.Wheel(steps))
                    return;
            }
        }

        /// <summary>Something has another size: all of it is placed again before the next event or painting.</summary>
        public void InvalidateLayout() => _isLayoutOld = true;

        /// <summary>This has to be painted again.</summary>
        public void Damage(Rect area) => _damage = _damage.Union(area.Intersect(new Rect(0, 0, Width, Height)));

        /// <summary>Paints what changed since the last time.</summary>
        /// <returns>What that was; empty for nothing.</returns>
        public Rect Paint(Canvas canvas)
        {
            Layout();
            var area = _damage;
            _damage = default;
            if (area.IsEmpty)
                return area;
            var clip = canvas.Narrow(area);
            canvas.Fill(area, Theme.Background);
            _content?.PaintAll(canvas);
            foreach (var layer in _layers)
                layer.Widget.PaintAll(canvas);
            canvas.Restore(clip);
            return area;
        }

        /// <summary>It is not shown any more, and nothing in it.</summary>
        internal void Forget(Widget widget)
        {
            if (_held != null && _held.IsIn(widget))
                _held = null;
            if (Focused != null && Focused.IsIn(widget))
                Focus(null);
        }

        internal void Layout()
        {
            // What is placed may ask again, once it knows its size; twice is enough for all there is.
            for (var i = 0; i < 2 && _isLayoutOld; i++)
            {
                _isLayoutOld = false;
                var all = new Rect(0, 0, Width, Height);
                _content?.Place(all);
                foreach (var layer in _layers)
                    layer.Widget.Place(all);
            }
        }

        private void DamageAll() => _damage = new Rect(0, 0, Width, Height);

        private void MoveFocus(bool isBack)
        {
            var all = new List<Widget>();
            Collect(Top, all);
            if (all.Count == 0)
                return;
            var at = Focused == null ? -1 : all.IndexOf(Focused);
            at = isBack ? (at <= 0 ? all.Count : at) - 1 : (at + 1) % all.Count;
            Focus(all[at]);
        }

        private static void Collect(Widget widget, List<Widget> all)
        {
            if (!widget.IsVisible || !widget.IsEnabled)
                return;
            if (widget.CanFocus)
                all.Add(widget);
            for (var i = 0; i < widget.ChildCount; i++)
                Collect(widget.ChildAt(i), all);
        }

        private readonly struct Layer
        {
            public Layer(Widget widget, Widget focusBefore)
            {
                Widget = widget;
                FocusBefore = focusBefore;
            }

            public Widget Widget { get; }

            public Widget FocusBefore { get; }
        }
    }
}
