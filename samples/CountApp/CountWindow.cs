using DotOS.Gui;

namespace DotOS.Samples.CountApp
{
    /// <summary>Text to type into, and below it the count, always up to date.</summary>
    public sealed class CountWindow
    {
        private readonly TextArea _text = new TextArea(50, 12);
        private readonly Label _count = new Label(TextCount.Describe(string.Empty));

        public CountWindow(GuiWindow window)
        {
            _text.Edited = () => _count.Text = TextCount.Describe(_text.Text);
            var all = Stack.Down().Add(_text, fills: true).Add(_count);
            all.Padding = -1;
            window.Content = all;
            window.Surface.Focus(_text);
        }

        public string Count => _count.Text;
    }
}
