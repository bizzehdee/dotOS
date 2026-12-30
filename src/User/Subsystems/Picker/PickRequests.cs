#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.PickerSubsystem
{
    /// <summary>One question to the person, from an app.</summary>
    internal sealed class PickRequest
    {
        public PickRequest(ulong app, string appName, PickKind kind, string name, Notification done)
        {
            App = app;
            AppName = appName;
            Kind = kind;
            Name = name;
            Done = done;
        }

        public ulong App { get; }

        public string AppName { get; }

        public PickKind Kind { get; }

        /// <summary>What the app proposes, and what was picked once that <see cref="IsAnswered"/>.</summary>
        public string Name { get; set; }

        public Notification Done { get; }

        /// <summary>Under the lock of <see cref="PickRequests"/>, as the next two.</summary>
        public bool IsAnswered { get; set; }

        /// <summary>The app has ended: the window goes, and nobody takes the answer.</summary>
        public bool IsOver { get; set; }

        /// <summary>What was picked; none when the person wanted none.</summary>
        public Endpoint Session { get; set; }
    }

    /// <summary>Serves <see cref="IPicker"/>: the questions there are, and what each app got (#186). Tested on the host.</summary>
    internal sealed class PickRequests : IPicker
    {
        /// <summary>Each has a window.</summary>
        public const int MaxRequests = 4;

        public const ulong AskedBit = 1 << 13;

        private const int MaxNameLength = 255;

        private readonly Lock _lock = new Lock();
        private readonly Notification _asked;
        private readonly List<PickRequest> _requests = new List<PickRequest>();         // until they are answered and that was taken
        private readonly List<PickRequest> _new = new List<PickRequest>();              // without a window
        private readonly List<Opened> _open = new List<Opened>();

        /// <param name="asked"><see cref="AskedBit"/> is signalled after each change that is for the windows.</param>
        public PickRequests(Notification asked) => _asked = asked;

        public Status Ask(ulong app, string appName, PickKind kind, string name, Notification done)
        {
            var status = IpcServer.CallerBadge != IPicker.ApiNativeBadge ? Status.MissingRights
                : app == IPicker.AllApps || kind > PickKind.Folder || !done.IsValid || !IsName(name) ? Status.InvalidArgument
                : Add(new PickRequest(app, appName, kind, name, done));
            if (status == Status.Ok)
                _asked.Signal(AskedBit);
            else if (done.IsValid)
                done.Close();
            return status;
        }

        public Status Take(ulong app, out Endpoint session, out string name)
        {
            session = default;
            name = string.Empty;
            if (IpcServer.CallerBadge != IPicker.ApiNativeBadge)
                return Status.MissingRights;
            _lock.Enter();
            var request = Find(app);
            var isAnswered = request != null && request.IsAnswered;
            if (isAnswered)
            {
                _requests.Remove(request!);
                session = request!.Session;
                name = request.Name;
            }

            _lock.Exit();
            return request == null ? Status.NotFound : !isAnswered ? Status.WouldBlock : session.IsValid ? Status.Ok : Status.NotFound;
        }

        public Status End(ulong app)
        {
            if (IpcServer.CallerBadge != IPicker.ApiNativeBadge)
                return Status.MissingRights;
            var closed = new List<Opened>();
            _lock.Enter();
            for (var i = _requests.Count - 1; i >= 0; i--)
            {
                if (app != IPicker.AllApps && _requests[i].App != app)
                    continue;
                _requests[i].IsOver = true;
                _requests.RemoveAt(i);
            }

            for (var i = _open.Count - 1; i >= 0; i--)
            {
                if (app != IPicker.AllApps && _open[i].App != app)
                    continue;
                closed.Add(_open[i]);
                _open.RemoveAt(i);
            }

            _lock.Exit();
            foreach (var each in closed)
                Close(each.Session);
            _asked.Signal(AskedBit);
            return Status.Ok;
        }

        /// <summary>The oldest question that has no window yet; null without one.</summary>
        public PickRequest? Next()
        {
            _lock.Enter();
            PickRequest? next = null;
            while (next == null && _new.Count != 0)
            {
                next = _new[0].IsOver ? null : _new[0];
                if (next == null)
                    _new[0].Done.Close();
                _new.RemoveAt(0);
            }

            _lock.Exit();
            return next;
        }

        /// <summary>Whether nobody waits for the answer any more. <see cref="Answer"/> has to be called all the same.</summary>
        public bool IsOver(PickRequest request)
        {
            _lock.Enter();
            var isOver = request.IsOver;
            _lock.Exit();
            return isOver;
        }

        /// <param name="session">What was picked; none when the person wanted none.</param>
        public void Answer(PickRequest request, Endpoint session, string name)
        {
            _lock.Enter();
            var isOver = request.IsOver;
            if (!isOver)
            {
                request.Session = session;
                request.Name = session.IsValid ? name : string.Empty;
                request.IsAnswered = true;
                if (session.IsValid)
                    _open.Add(new Opened(request.App, session));
            }

            _lock.Exit();
            if (isOver && session.IsValid)
                Close(session);
            if (!isOver)
                request.Done.Signal(IPicker.DoneBit);
            request.Done.Close();
        }

        // Not one that is a path, or that could make the dialog say something else.
        private static bool IsName(string name)
        {
            if (name == null || name.Length > MaxNameLength)
                return false;
            foreach (var letter in name.AsSpan())
            {
                if (letter < ' ' || letter == '/' || letter == '\\' || letter == '\x7F')
                    return false;
            }

            return true;
        }

        private static void Close(Endpoint session)
        {
            new FileSystemProxy(session).Close();
            session.Close();
        }

        private Status Add(PickRequest request)
        {
            Forget(request.App);
            _lock.Enter();
            var waiting = 0;
            foreach (var each in _requests)
                waiting += each.IsAnswered ? 0 : 1;
            var open = 0;
            foreach (var each in _open)
                open += each.App == request.App ? 1 : 0;
            var status = Find(request.App) != null ? Status.AlreadyExists
                : waiting >= MaxRequests || open >= IPicker.MaxOpen ? Status.QuotaExceeded
                : Status.Ok;
            if (status == Status.Ok)
            {
                _requests.Add(request);
                _new.Add(request);
            }

            _lock.Exit();
            return status;
        }

        // What the app has closed by itself does not count any more. Not under the lock, as FileSystem is asked.
        private void Forget(ulong app)
        {
            var mine = new List<Opened>();
            _lock.Enter();
            foreach (var each in _open)
            {
                if (each.App == app)
                    mine.Add(each);
            }

            _lock.Exit();
            foreach (var each in mine)
            {
                if (new FileSystemProxy(each.Session).MaxBytes(out _) != Status.PeerDied)
                    continue;
                _lock.Enter();
                var isMine = _open.Remove(each);
                _lock.Exit();
                if (isMine)
                    each.Session.Close();
            }
        }

        // Under the lock.
        private PickRequest? Find(ulong app)
        {
            foreach (var each in _requests)
            {
                if (each.App == app)
                    return each;
            }

            return null;
        }

        private sealed class Opened
        {
            public Opened(ulong app, Endpoint session)
            {
                App = app;
                Session = session;
            }

            public ulong App { get; }

            public Endpoint Session { get; }
        }
    }
}
