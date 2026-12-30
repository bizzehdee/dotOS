using System;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>Shows a part of something that is higher than there is room for. What gets the focus in it comes into sight.</summary>
    public sealed class ScrollView : Widget
    {
        private const int WheelLines = 3;
        private readonly Widget _content;
        private readonly ScrollBar _bar;

        public ScrollView(Widget content)
        {
            _content = content;
            _bar = new ScrollBar(PlaceContent);
            Adopt(content);
            Adopt(_bar);
        }

        /// <summary>How much is above of what is seen.</summary>
        public int Position => _bar.Position;

        public override int ChildCount => 2;

        public override Widget ChildAt(int index) => index == 0 ? _content : _bar;

        public void ScrollTo(int position) => _bar.MoveTo(position);

        public override Size Measure(int width)
        {
            var size = _content.Measure(Math.Max(0, width - Theme.ScrollBar));
            return new Size(Math.Min(width, size.Width + Theme.ScrollBar), size.Height);
        }

        public override void Paint(Canvas canvas)
        {
        }

        public override bool KeyDown(KeyPress key)
        {
            switch (key.Code)
            {
                case KeyCode.PageUp:
                    return _bar.MoveTo(Position - Bounds.Height);
                case KeyCode.PageDown:
                    return _bar.MoveTo(Position + Bounds.Height);
                case KeyCode.Up:
                    return _bar.MoveTo(Position - Theme.Text.LineHeight);
                case KeyCode.Down:
                    return _bar.MoveTo(Position + Theme.Text.LineHeight);
                default:
                    return false;
            }
        }

        public override bool Wheel(int steps) => _bar.MoveTo(Position + (steps * WheelLines * Theme.Text.LineHeight));

        public override void Reveal(Rect area) => _bar.Show(area.Top + Position, area.Bottom + Position);

        protected override void Arrange()
        {
            _bar.Set(_content.Measure(Math.Max(0, Bounds.Width - Theme.ScrollBar)).Height, Bounds.Height);
            _bar.Place(new Rect(Bounds.Width - Theme.ScrollBar, 0, Theme.ScrollBar, Bounds.Height));
            PlaceContent();
        }

        private void PlaceContent() =>
            _content.Place(new Rect(0, -Position, Math.Max(0, Bounds.Width - Theme.ScrollBar), Math.Max(Bounds.Height, _bar.Total)));
    }
}
