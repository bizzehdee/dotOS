using System;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>A key that was pressed, or is held.</summary>
    public readonly struct KeyPress
    {
        public KeyPress(KeyCode code, Modifiers modifiers = Modifiers.None, char character = '\0')
        {
            Code = code;
            Modifiers = modifiers;
            Character = character;
        }

        public KeyCode Code { get; }

        public Modifiers Modifiers { get; }

        /// <summary>What it types; 0 for none.</summary>
        public char Character { get; }

        public bool Has(Modifiers modifier) => (Modifiers & modifier) != 0;
    }

    /// <summary>
    /// A part of a window, with its parts in it. Its parent says where it is (<see cref="Place"/>); it says how large it would like to be (<see cref="Measure"/>), paints itself,
    /// and is told of keys while it has the focus and of the pointer while that is over it. For the thread that runs the window alone.
    /// </summary>
    public abstract class Widget
    {
        /// <summary>For <see cref="Measure"/>: as wide as it likes.</summary>
        public const int Unlimited = 1 << 20;

        private Surface _surface;
        private bool _isHidden;
        private bool _isDisabled;

        /// <summary>In its parent's coordinates.</summary>
        public Rect Bounds { get; private set; }

        public Widget Parent { get; private set; }

        /// <summary>Where it is shown; null while it is nowhere.</summary>
        public Surface Surface => Parent != null ? Parent.Surface : _surface;

        public bool IsVisible
        {
            get => !_isHidden;
            set
            {
                if (_isHidden != value)
                    return;
                // Where it was, or where it is now.
                Invalidate();
                _isHidden = !value;
                Changed();
            }
        }

        public bool IsEnabled
        {
            get => !_isDisabled;
            set
            {
                if (_isDisabled != value)
                    return;
                _isDisabled = !value;
                Invalidate();
            }
        }

        public bool HasFocus => Surface?.Focused == this;

        public virtual int ChildCount => 0;

        /// <summary>Whether it takes keys at all.</summary>
        public virtual bool CanFocus => false;

        protected Theme Theme => Surface.Theme;

        public virtual Widget ChildAt(int index) => null;

        /// <summary>How large it would like to be when it can be this wide at most. It may get another size.</summary>
        public abstract Size Measure(int width);

        /// <summary>Paints it, but not its parts, which come after. Its upper left corner is 0, 0, and nothing gets outside of it.</summary>
        public abstract void Paint(Canvas canvas);

        /// <summary>For parents: puts it somewhere. It places its parts when its size changed, or when something in it asked for that.</summary>
        public void Place(Rect bounds)
        {
            if (!Bounds.Is(bounds))
            {
                Invalidate();
                Bounds = bounds;
                Invalidate();
            }

            Arrange();
        }

        /// <summary>A key, for it or for a part of it that did not want it. True when it is dealt with.</summary>
        public virtual bool KeyDown(KeyPress key) => false;

        /// <summary>A key that nobody with the focus wanted: whoever has it as a shortcut takes it.</summary>
        public virtual bool Shortcut(KeyPress key)
        {
            for (var i = 0; i < ChildCount; i++)
            {
                var child = ChildAt(i);
                if (child.IsVisible && child.IsEnabled && child.Shortcut(key))
                    return true;
            }

            return false;
        }

        /// <summary>The left button at this place. True when it wants to hear of the pointer until the button is released.</summary>
        public virtual bool PointerDown(int x, int y, Modifiers modifiers) => false;

        /// <summary>The pointer is over it, or a button that it wanted is held.</summary>
        public virtual void PointerMove(int x, int y)
        {
        }

        public virtual void PointerUp(int x, int y)
        {
        }

        /// <summary>Steps towards the user. True when it is dealt with.</summary>
        public virtual bool Wheel(int steps) => false;

        /// <summary>It has the focus now, or not any more.</summary>
        public virtual void FocusChanged() => Invalidate();

        /// <summary>One of its parts wants this area, in its own coordinates, to be seen.</summary>
        public virtual void Reveal(Rect area)
        {
        }

        /// <summary>It looks different: paints all of it again.</summary>
        public void Invalidate() => Invalidate(new Rect(0, 0, Bounds.Width, Bounds.Height));

        public void Invalidate(Rect area)
        {
            var widget = this;
            while (true)
            {
                area = area.Intersect(new Rect(0, 0, widget.Bounds.Width, widget.Bounds.Height));
                if (area.IsEmpty || widget._isHidden)
                    return;
                area = area.Offset(widget.Bounds.Left, widget.Bounds.Top);
                if (widget.Parent == null)
                    break;
                widget = widget.Parent;
            }

            widget._surface?.Damage(area);
        }

        /// <summary>It looks different and may need another size.</summary>
        public void Changed()
        {
            Invalidate();
            Surface?.InvalidateLayout();
        }

        /// <summary>Whether it is this one or a part of it.</summary>
        public bool IsIn(Widget other)
        {
            for (var widget = this; widget != null; widget = widget.Parent)
            {
                if (widget == other)
                    return true;
            }

            return false;
        }

        /// <summary>Places the parts in what <see cref="Bounds"/> has.</summary>
        protected virtual void Arrange()
        {
        }

        /// <summary>For parents, about a part that they got. One is in one place only.</summary>
        protected void Adopt(Widget child)
        {
            if (child.Parent != null)
                throw new Exception();                // a mistake of the app: it is in another one already
            child.Parent = this;
            Changed();
        }

        /// <summary>For parents, about a part that they do not have any more.</summary>
        protected void Abandon(Widget child)
        {
            child.Invalidate();
            Surface?.Forget(child);
            child.Parent = null;
            Changed();
        }

        internal void ShowOn(Surface surface) => _surface = surface;

        /// <summary>From the surface's coordinates to its own.</summary>
        internal Rect OnSurface()
        {
            var area = Bounds;
            for (var widget = Parent; widget != null; widget = widget.Parent)
                area = area.Offset(widget.Bounds.Left, widget.Bounds.Top);
            return area;
        }

        internal bool CanBeUsed()
        {
            for (var widget = this; widget != null; widget = widget.Parent)
            {
                if (widget._isHidden || widget._isDisabled)
                    return false;
            }

            return true;
        }

        internal void PaintAll(Canvas canvas)
        {
            if (_isHidden)
                return;
            canvas.Translate(Bounds.Left, Bounds.Top);
            var clip = canvas.Narrow(new Rect(0, 0, Bounds.Width, Bounds.Height));
            if (!canvas.Clip.IsEmpty)
            {
                Paint(canvas);
                for (var i = 0; i < ChildCount; i++)
                    ChildAt(i).PaintAll(canvas);
            }

            canvas.Restore(clip);
            canvas.Translate(-Bounds.Left, -Bounds.Top);
        }

        /// <summary>The innermost at a place in its own coordinates.</summary>
        internal Widget At(int x, int y)
        {
            for (var i = ChildCount - 1; i >= 0; i--)
            {
                var child = ChildAt(i);
                if (!child._isHidden && child.Bounds.Contains(x, y))
                    return child.At(x - child.Bounds.Left, y - child.Bounds.Top);
            }

            return this;
        }
    }
}
