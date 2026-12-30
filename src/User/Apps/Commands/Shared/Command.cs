#nullable enable
using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.ShellCommands
{
    /// <summary>The way in for each of the shell's commands that is a program of its own (#228).</summary>
    internal static class Command
    {
        /// <summary>Runs a command for files; its status is 0 when it did what it should, and else it has said why not.</summary>
        public static int Run(Func<CommandFiles, bool> run)
        {
            if (NativeApi.Console(out var console) != Status.Ok)
                return 1;
            Action<string> writeLine = line => console.Write(line + "\n");
            var api = new NativeApiProxy(new Endpoint(InitialHandles.Get(NativeApi.ApiHandle)));
            if (api.Handed(out var names, out var text) == Status.Ok)
                return run(new CommandFiles(new OpenedDirectory(names), text, writeLine)) ? 0 : 1;
            // By its name alone, as the desktop or run start it.
            writeLine("this is a command of the shell, which has to say what it is for");
            return 1;
        }
    }
}
