namespace DkApp
{
    /// <summary>The app's logic, kept apart from Main so the host tests can call it.</summary>
    public static class Greeting
    {
        public static string For(string[] args) =>
            args.Length == 0 ? "DkApp: hello" : "DkApp: hello, " + string.Join(", ", args);
    }
}
