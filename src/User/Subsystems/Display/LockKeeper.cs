#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// What the <see cref="ScreenLock"/> needs from elsewhere (#98), on a thread of its own: its settings from Config, and the hash, which is slow on purpose. What was typed is
    /// in no line of the log.
    /// </summary>
    internal sealed class LockKeeper
    {
        private const string HashKey = "screen-lock";
        private const string IdleKey = "lock-minutes";
        private const ulong LookMilliseconds = 250;
        private const ulong LookNanoseconds = LookMilliseconds * 1_000_000;

        // Then there is no system volume, and so nothing of the owner's either.
        private const ulong PatienceNanoseconds = 10_000_000_000;

        private readonly ConfigProxy _settings;
        private readonly Notification _changed;
        private readonly Scene _scene;

        private LockKeeper(ConfigProxy settings, Notification changed, Scene scene)
        {
            _settings = settings;
            _changed = changed;
            _scene = scene;
        }

        /// <param name="settings">Display's section.</param>
        public static bool Start(Endpoint settings, Scene scene)
        {
            var changed = Notification.Create(out var status);
            return status == Status.Ok && Thread.Start(new LockKeeper(new ConfigProxy(settings), changed, scene).Run) != null;
        }

        private void Run()
        {
            var watched = _changed.ForSignalling(out var made);
            if (made == Status.Ok)
            {
                _settings.Watch(watched);
                watched.Close();
            }

            var begun = Clock.MonotonicNanoseconds;
            while (_settings.IsLoaded(out var isLoaded) != Status.Ok || !isLoaded)
            {
                if (Clock.MonotonicNanoseconds - begun > PatienceNanoseconds)
                {
                    Debug.Print("the settings are not there yet: the screen is open until they are");
                    break;
                }

                Thread.Sleep(LookMilliseconds);
            }

            Read();
            // Until now what is typed goes nowhere.
            Debug.Print("knows whether there is a lock");
            while (true)
            {
                if (_changed.Wait(LookNanoseconds, out _) == Status.Ok)
                    Read();
                _scene.Enter();
                var work = _scene.Lock.TakeWork();
                _scene.Leave();
                if (work != null)
                    Do(work);
            }
        }

        private void Read()
        {
            var status = _settings.Get(HashKey, out var hash);
            if (status != Status.Ok)
                Debug.Print("the lock's setting cannot be read: " + ((ulong)status).ToString());
            if (_settings.Get(IdleKey, out var minutes) != Status.Ok || !int.TryParse(minutes, out var idle))
                idle = 0;
            var desktop = _scene.Enter();
            _scene.Lock.Set(status == Status.Ok ? hash : string.Empty, idle);
            desktop?.LockChanged();
            _scene.Leave();
        }

        private void Do(LockWork work)
        {
            var isRight = false;
            string? kept = null;
            if (!work.IsNew)
                isRight = LockHash.Matches(work.Typed, work.Hash);
            else
                kept = work.Typed.Length == 0 ? string.Empty : Make(work.Typed);
            Array.Clear(work.Typed, 0, work.Typed.Length);
            // The hash took 32 MiB, which others can have again now.
            CurrentProcess.CollectGarbage();
            // Not before the settings were read: it could take the place of a lock that nobody knows of yet.
            if (work.IsNew && kept != null && (_settings.IsLoaded(out var isLoaded) != Status.Ok || !isLoaded || _settings.Set(HashKey, kept) != Status.Ok))
                kept = null;
            Debug.Print(!work.IsNew ? (isRight ? "the PIN was right" : "the PIN was wrong") : kept == null ? "the lock could not be kept" : kept.Length == 0 ? "the lock was removed" : "a lock was set");
            var desktop = _scene.Enter();
            if (work.IsNew)
                _scene.Lock.Kept(kept);
            else
                _scene.Lock.Compared(isRight);
            desktop?.LockChanged();
            _scene.Leave();
        }

        private static string? Make(char[] typed)
        {
            var salt = new byte[LockHash.SaltBytes];
            for (var i = 0; i < salt.Length; i += sizeof(ulong))
            {
                if (CurrentProcess.RandomNumber(out var number) != Status.Ok)
                    return null;
                for (var j = 0; j < sizeof(ulong); j++)
                    salt[i + j] = (byte)(number >> (8 * j));
            }

            return LockHash.Make(typed, salt);
        }
    }
}
