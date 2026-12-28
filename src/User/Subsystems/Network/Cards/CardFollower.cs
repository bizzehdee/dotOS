#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The thread that gives the stack the cards which Device publishes, and takes them away again (#88).</summary>
    internal sealed class CardFollower
    {
        // Device tells of each change; this is for a Device that was restarted and has forgotten who to tell.
        private const ulong LookAgainNanoseconds = 5 * StackState.Second;

        private readonly DeviceManagerProxy _devices;
        private readonly StackRunner _runner;
        private readonly Notification _changed;
        private readonly Action _prepare;

        private CardFollower(DeviceManagerProxy devices, StackRunner runner, Notification changed, Action prepare)
        {
            _prepare = prepare;
            _devices = devices;
            _runner = runner;
            _changed = changed;
        }

        /// <param name="prepare">What has to be done before the first card is there; it may take some seconds.</param>
        public static bool Start(Endpoint devices, StackRunner runner, Action prepare)
        {
            var changed = Notification.Create(out var status);
            return status == Status.Ok && Thread.Start(new CardFollower(new DeviceManagerProxy(devices), runner, changed, prepare).Follow) != null;
        }

        private void Follow()
        {
            _prepare();
            while (true)
            {
                var signaller = _changed.ForSignalling(out var status);
                if (status == Status.Ok)
                {
                    _devices.WatchPublished(signaller);
                    signaller.Close();
                }

                while (_changed.Wait(LookAgainNanoseconds, out _) == Status.Ok)
                    Look();
                Look();
            }
        }

        private void Look()
        {
            var names = new List<string>();
            var publications = new List<ulong>();
            Status status;
            ulong last = 0;
            while ((status = _devices.NextPublished(last, out var name, out var publication, out _, out _)) == Status.Ok)
            {
                last = publication;
                names.Add(name);
                publications.Add(publication);
            }

            if (status != Status.NotFound)
                return;                                     // Device is restarting: nothing is known
            _runner.RemoveCards(card => !publications.Contains(card.Publication));
            for (var i = 0; i < names.Count; i++)
            {
                if (!_runner.HasCard(publications[i]) && _devices.OpenSession(names[i], out var session) == Status.Ok && !_runner.AddCard(names[i], publications[i], session))
                {
                    session.Close();
                    Debug.Print(names[i] + " cannot be used");
                }
            }
        }
    }
}
