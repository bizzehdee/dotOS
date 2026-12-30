using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Samples.GuessApp
{
    /// <summary>Plays <see cref="Game"/> in the terminal that it was started from.</summary>
    public static class Program
    {
        private const ulong Second = 1_000_000_000;

        public static int Main()
        {
            if (NativeApi.Console(out var console) != Status.Ok || CurrentProcess.RandomNumber(out var random) != Status.Ok)
                return 1;

            // What is typed comes here from now on, until the session is closed.
            var ready = Notification.Create(out var status);
            if (status != Status.Ok || console.Open(ready.ForSignalling(out _), out var session) != Status.Ok)
                return 1;

            var game = new Game((int)(random % Game.Largest) + 1);
            console.Write($"I'm thinking of a number from 1 to {Game.Largest}. What is it?\n");
            while (!game.IsOver)
            {
                status = console.Read(session, out var line);
                if (status == Status.Ok)
                    console.Write(game.Answer(line) + "\n");
                else if (status == Status.WouldBlock)
                    ready.Wait(Second, out _);
                else
                    return 1;               // the terminal is gone
            }

            console.Close(session);
            return 0;
        }
    }
}
