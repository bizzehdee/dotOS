using System;
using DotOS.Interfaces;

namespace DotOS.Gui
{
    /// <summary>
    /// Asks the person something, over the window. Escape is the last answer, which therefore is the one that changes nothing. It is the app that asks: what the system asks is
    /// in a window of its own.
    /// </summary>
    public sealed class Question : Widget
    {
        private const int LargestWidth = 420;

        private readonly Action<int> _answered;
        private readonly int _last;
        private readonly Panel _panel;
        private readonly Button _first;

        private Question(string text, Action<int> answered, string[] answers)
        {
            _answered = answered;
            _last = answers.Length - 1;
            var buttons = Stack.Across().Add(new Label(string.Empty), fills: true);
            for (var i = 0; i < answers.Length; i++)
            {
                var index = i;
                var button = new Button(answers[i], () => Answer(index));
                _first ??= button;
                buttons.Add(button);
            }

            _panel = Stack.Down().Add(new Label(text) { Wraps = true }, fills: true).Add(buttons);
            _panel.Padding = -1;
            Adopt(_panel);
        }

        public override int ChildCount => 1;

        /// <param name="answered">Gets the number of the answer, from 0, once the question is gone.</param>
        /// <param name="answers">What the buttons say. The first has the keys.</param>
        public static void Ask(Surface surface, string text, Action<int> answered, params string[] answers)
        {
            var question = new Question(text, answered, answers);
            surface.Open(question);
            surface.Focus(question._first);
        }

        public override Widget ChildAt(int index) => _panel;

        public override Size Measure(int width) => default;

        public override void Paint(Canvas canvas)
        {
            canvas.Fill(new Rect(0, 0, Bounds.Width, Bounds.Height), Theme.Shade);
            canvas.FillRound(_panel.Bounds, Theme.Radius, Theme.Background, Theme.Edge);
        }

        public override bool KeyDown(KeyPress key)
        {
            if (key.Code != KeyCode.Escape)
                return false;
            Answer(_last);
            return true;
        }

        protected override void Arrange()
        {
            var width = Math.Max(0, Math.Min(LargestWidth, Bounds.Width - (2 * Theme.Space)));
            var height = Math.Min(_panel.Measure(width).Height, Math.Max(0, Bounds.Height - (2 * Theme.Space)));
            _panel.Place(new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height));
        }

        // Closed first: whoever hears it may ask something else.
        private void Answer(int index)
        {
            Surface?.Close(this);
            _answered(index);
        }
    }
}
