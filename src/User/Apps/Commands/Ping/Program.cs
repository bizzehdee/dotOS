using DotOS.Abi;
using DotOS.Api;

namespace DotOS.ShellCommands
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (NativeApi.Console(out var console) != Status.Ok)
                return 1;
            return PingMachine.Run(args, line => console.Write(line + "\n")) ? 0 : 1;
        }
    }
}
