#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>
    /// Between Display and Console (#94): Console's text comes to the <see cref="Scene"/>, and what is typed goes to Console, in the order in which it was typed.
    /// </summary>
    internal sealed class ConsoleLink : IConsoleScreen
    {
        private const ulong LookMilliseconds = 1000;
        private const ulong LookNanoseconds = LookMilliseconds * 1_000_000;

        private readonly ConsoleProxy _console;
        private readonly InputProxy _input;
        private readonly Scene _scene;
        private readonly Endpoint _screen;

        private ConsoleLink(ConsoleProxy console, InputProxy input, Scene scene, Endpoint screen)
        {
            _console = console;
            _input = input;
            _scene = scene;
            _screen = screen;
        }

        public static bool Start(Endpoint console, Endpoint input, Scene scene)
        {
            var screen = Endpoint.Create(out var status);
            var ready = Notification.Create(out var made);
            if (status != Status.Ok || made != Status.Ok)
                return false;
            var link = new ConsoleLink(new ConsoleProxy(console), new InputProxy(input), scene, screen);
            return Thread.Start(() => IpcServer.Serve(screen, new ConsoleScreenDispatcher(link))) != null && Thread.Start(link.KeepAttached) != null
                && Thread.Start(() => link.PassOn(ready)) != null;
        }

        public Status Write(string text)
        {
            if (text == null)
                return Status.InvalidArgument;
            _scene.Write(text);
            return Status.Ok;
        }

        public Status SetPrompting(bool isPrompting)
        {
            _scene.SetPrompting(isPrompting);
            return Status.Ok;
        }

        // Console forgets its screen when it is started again, and Display its text when it is.
        private void KeepAttached()
        {
            ulong attached = 0;
            while (true)
            {
                var generation = _scene.TextGeneration;
                if (generation != 0 && (generation != attached || (_console.HasScreen(out var has) == Status.Ok && !has)))
                {
                    var screen = _screen.ForSending(0, out var status);
                    if (status == Status.Ok)
                    {
                        status = _console.UseScreen(screen);
                        screen.Close();
                    }

                    attached = status == Status.Ok ? generation : 0;
                }

                Thread.Sleep(LookMilliseconds);
            }
        }

        // Every event, also when it is for nobody: Input gives them to nobody else. It is asked again every second, as an Input that was started again has forgotten
        // the subscription.
        private void PassOn(Notification ready)
        {
            ulong subscription = 0;
            while (true)
            {
                Status status;
                while ((status = _input.Next(subscription, out var kind, out _, out _, out var character, out var x, out var y, out _)) == Status.Ok)
                    PassOn(kind, character, x, y);
                if (status == Status.WouldBlock)
                {
                    ready.Wait(LookNanoseconds, out _);
                    continue;
                }

                var signaller = ready.ForSignalling(out var made);
                if (made == Status.Ok)
                {
                    made = _input.Subscribe(signaller, out subscription);
                    signaller.Close();
                }

                if (made != Status.Ok)
                    Thread.Sleep(LookMilliseconds);
            }
        }

        private void PassOn(InputEventKind kind, char character, int x, int y)
        {
            switch (kind)
            {
                case InputEventKind.PointerMove:
                    _scene.MovePointer(x, y);
                    break;
                case InputEventKind.PointerAbsolute:
                    _scene.PlacePointer(x, y);
                    break;
                case InputEventKind.KeyDown or InputEventKind.KeyRepeat when character != '\0' && _scene.IsTypingToConsole:
                    _console.Type(character);
                    break;
            }
        }
    }
}
