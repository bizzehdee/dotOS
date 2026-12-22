namespace DkApp
{
    /// <summary>The app's logic, kept apart from Main so the host tests can call it.</summary>
    public static class Greeting
    {
        public static string For(string[] args) =>
            args.Length == 0 ? "hello" : "hello, " + string.Join(", ", args);
    }
}
