namespace DkGuiApp
{
    /// <summary>The app's logic, kept apart from the window so the host tests can call it.</summary>
    public sealed class Counter
    {
        public int Value { get; private set; }

        public string Text => Value == 0 ? "Nothing counted yet" : Value == 1 ? "Counted once" : "Counted " + Value.ToString() + " times";

        public void Count() => Value++;

        public void StartAgain() => Value = 0;
    }
}
