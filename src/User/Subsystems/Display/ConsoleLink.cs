#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DisplaySubsystem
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

        public Status SetPrompting(ulong prompt, string question, bool canBeOnce)
        {
            if (question == null)
                return Status.InvalidArgument;
            _scene.Enter()?.SetPrompting(prompt, question, canBeOnce);
            _scene.Leave();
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
                while ((status = _input.Next(subscription, out var kind, out var code, out var modifiers, out var character, out var x, out var y, out var button)) == Status.Ok)
                    PassOn(kind, code, modifiers, character, x, y, button);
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

        private void PassOn(InputEventKind kind, KeyCode code, Modifiers modifiers, char character, int x, int y, byte button)
        {
            var isForConsole = false;
            var desktop = _scene.Enter();
            switch (kind)
            {
                case InputEventKind.KeyDown or InputEventKind.KeyRepeat or InputEventKind.KeyUp:
                    // Without a screen there are no windows either.
                    isForConsole = desktop?.Key(kind, code, modifiers, character) ?? (kind != InputEventKind.KeyUp && character != '\0');
                    break;
                case InputEventKind.PointerMove:
                    desktop?.PointerBy(x, y, modifiers);
                    break;
                case InputEventKind.PointerAbsolute:
                    desktop?.PointerAt(x, y, modifiers);
                    break;
                case InputEventKind.Button:
                    desktop?.Button(button, y != 0, modifiers);
                    break;
                case InputEventKind.Wheel:
                    desktop?.Wheel(x, y, modifiers);
                    break;
            }

            var answer = PromptAnswer.No;
            var prompt = 0UL;
            var isAnswer = desktop != null && desktop.TakeAnswer(out prompt, out answer);
            _scene.Leave();
            // Not with the lock: Console answers with text for the screen.
            if (isAnswer)
                _console.Answer(prompt, answer);
            if (isForConsole)
                _console.Type(character);
        }
    }
}
