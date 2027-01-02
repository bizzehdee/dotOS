using DotOS.Gui;

namespace DkGuiApp
{
    /// <summary>What is in the window: it shows a <see cref="Counter"/>, and passes on what the person does.</summary>
    public sealed class CounterWindow
    {
        private readonly Counter _counter = new Counter();
        private readonly Label _text;

        public CounterWindow(GuiWindow window)
        {
            _text = new Label(_counter.Text);
            var count = new Button("Count", Count);
            var all = Stack.Down().Add(_text).Add(Stack.Across().Add(count).Add(new Button("Start again", StartAgain)));
            all.Padding = -1;               // the theme's own
            window.Content = all;
            window.Surface.Focus(count);    // so Space and Enter count

            // The keys that no widget wanted.
            window.KeyPressed += key =>
            {
                if (key.Character == 'r')
                    StartAgain();
            };
        }

        private void Count()
        {
            _counter.Count();
            _text.Text = _counter.Text;
        }

        private void StartAgain()
        {
            _counter.StartAgain();
            _text.Text = _counter.Text;
        }
    }
}
