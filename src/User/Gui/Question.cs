using System;
using DotOS.Interfaces;

namespace DotOS.Gui
{
    /// <summary>
    /// Asks the person something, over the window. Escape is none of the answers. It is the app that asks: what the system asks is
    /// in a window of its own.
    /// </summary>
    public sealed class Question : Widget
    {
        /// <summary>The person did not want to answer.</summary>
        public const int None = -1;

        private const int LargestWidth = 420;

        private readonly Action<int> _answered;
        private readonly Stack _panel;
        private readonly Button _first;

        private Question(string text, TextBox box, Action<int> answered, string[] answers)
        {
            _answered = answered;
            var buttons = Stack.Across().Add(new Label(string.Empty), fills: true);
            for (var i = 0; i < answers.Length; i++)
            {
                var index = i;
                var button = new Button(answers[i], () => Answer(index));
                _first ??= button;
                buttons.Add(button);
            }

            _panel = Stack.Down().Add(new Label(text) { Wraps = true }, fills: true);
            if (box != null)
                _panel.Add(box);
            _panel.Add(buttons);
            _panel.Padding = -1;
            Adopt(_panel);
        }

        public override int ChildCount => 1;

        /// <param name="answered">Gets the number of the answer, from 0, or <see cref="None"/>, once the question is gone.</param>
        /// <param name="answers">What the buttons say. The first has the keys.</param>
        public static void Ask(Surface surface, string text, Action<int> answered, params string[] answers)
        {
            var question = new Question(text, null, answered, answers);
            surface.Open(question);
            surface.Focus(question._first);
        }

        /// <summary>Asks for a line of text.</summary>
        /// <param name="proposed">What is there at first, selected.</param>
        /// <param name="answered">Gets what was typed, or null when the person does not want to say.</param>
        /// <param name="accept">What the button for it says.</param>
        public static void AskText(Surface surface, string text, string proposed, Action<string> answered, string accept)
        {
            var box = new TextBox(30) { Text = proposed };
            var question = new Question(text, box, index => answered(index == 0 ? box.Text : null), new[] { accept, "Cancel" });
            box.Submitted = () => question.Answer(0);
            surface.Open(question);
            surface.Focus(box);
            box.Select(0, box.Text.Length);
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
            Answer(None);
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
