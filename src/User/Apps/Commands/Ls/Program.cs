namespace DotOS.ShellCommands
{
    internal static class Program
    {
        private static int Main() => Command.Run(ListFiles.Run);
    }
}
