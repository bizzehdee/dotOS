using System;
using DotOS.Interfaces;

namespace DotOS.Gui
{
    /// <summary>Does something when it is clicked, or when Enter or Space is pressed while it has the focus.</summary>
    public sealed class Button : Widget
    {
        private string _text;
        private bool _isHeld;
        private bool _isOver;
        private bool _isOn;

        public Button(string text, Action clicked = null)
        {
            _text = text ?? string.Empty;
            Clicked = clicked;
        }

        public Action Clicked { get; set; }

        public string Text
        {
            get => _text;
            set
            {
                _text = value ?? string.Empty;
                Changed();
            }
        }

        /// <summary>It stands for something that is chosen, among others or by itself.</summary>
        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn == value)
                    return;
                _isOn = value;
                Invalidate();
            }
        }

        public override bool CanFocus => true;

        public override Size Measure(int width) =>
            new Size(Math.Min(width, Theme.Text.Measure(_text) + (4 * Theme.Space)), Theme.Text.LineHeight + Theme.Space);

        public override void Paint(Canvas canvas)
        {
            var all = new Rect(0, 0, Bounds.Width, Bounds.Height);
            canvas.FillRound(all, Theme.Radius, _isHeld && _isOver ? Theme.ButtonHeld : _isOn ? Theme.Accent : Theme.Button, HasFocus ? Theme.Accent : Theme.Edge);
            if (HasFocus)
                canvas.Frame(all.Inset(3), _isOn ? Theme.OnAccent : Theme.Accent);
            var width = Math.Min(Theme.Text.Measure(_text), Math.Max(0, Bounds.Width - (2 * Theme.Space)));
            var area = new Rect((Bounds.Width - width) / 2, (Bounds.Height - Theme.Text.LineHeight) / 2, width, Theme.Text.LineHeight);
            Label.PaintCut(canvas, Theme.Text, _text, area, !IsEnabled ? Theme.Faint : _isOn ? Theme.OnAccent : Theme.Foreground);
        }

        public override bool KeyDown(KeyPress key)
        {
            if (key.Code != KeyCode.Enter && key.Code != KeyCode.Space)
                return false;
            Clicked?.Invoke();
            return true;
        }

        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            _isHeld = _isOver = true;
            Invalidate();
            return true;
        }

        public override void PointerMove(int x, int y)
        {
            var isOver = IsOver(x, y);
            if (!_isHeld || isOver == _isOver)
                return;
            _isOver = isOver;
            Invalidate();
        }

        // Whoever changed their mind lets go beside it.
        public override void PointerUp(int x, int y)
        {
            _isHeld = false;
            Invalidate();
            if (IsOver(x, y))
                Clicked?.Invoke();
        }

        private bool IsOver(int x, int y) => new Rect(0, 0, Bounds.Width, Bounds.Height).Contains(x, y);
    }
}
