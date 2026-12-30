#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.PermissionsSubsystem
{
    /// <summary><see cref="IPermissions"/> (#213). Tested on the host.</summary>
    internal sealed class PermissionService : IPermissions
    {
        /// <summary>A permission that was not used for so long has to be asked for again.</summary>
        public const uint KeptDays = 90;

        private const ulong ChangedBit = 1;
        private const int BusyMilliseconds = 200;

        private readonly DecisionFile _decisions;
        private readonly IConsole _prompt;
        private readonly Func<uint> _today;
        private readonly Func<bool> _mayWait;
        private readonly Func<Action, bool> _startThread;
        private readonly Action<string> _audit;
        private Lock _lock = new Lock();            // held for each decision that is read or written
        private readonly List<RunAnswer> _answers = new List<RunAnswer>();
        private readonly List<string> _asking = new List<string>();
        private Notification _watcher;

        /// <param name="today">The day in days since 1970, or 0 while the clock is not set.</param>
        /// <param name="mayWait">Whether the disk may still be on its way, so that a question can wait for what is on it.</param>
        /// <param name="startThread">Runs something beside this; false when it cannot.</param>
        public PermissionService(DecisionFile decisions, IConsole prompt, Func<uint> today, Func<bool> mayWait, Func<Action, bool> startThread, Action<string> audit)
        {
            _decisions = decisions;
            _prompt = prompt;
            _today = today;
            _mayWait = mayWait;
            _startThread = startThread;
            _audit = audit;
        }

        public Status Allowed(string app, AppPermissions declared, out AppPermissions allowed)
        {
            allowed = AppPermissions.None;
            if (IpcServer.CallerBadge != IPermissions.ApiNativeBadge)
                return Status.MissingRights;
            if (string.IsNullOrEmpty(app))
                return Status.InvalidArgument;
            var found = AppPermissions.None;
            var status = Status.Ok;
            _lock.Enter();
            for (var i = 0; i < PermissionList.Count && status == Status.Ok; i++)
            {
                var permission = PermissionList.At(i);
                if ((declared & permission & ~PermissionList.Asked) == 0)
                    continue;
                status = _decisions.Read(app, permission, out var decision);
                if (status == Status.Ok && decision.State != PermissionState.Refused)
                    found |= permission;
            }

            _lock.Exit();
            if (status == Status.Ok)
                allowed = found;
            return status;
        }

        public Status Ask(string app, ulong run, AppPermissions permission, string what, string question)
        {
            if (IpcServer.CallerBadge != IPermissions.ApiNativeBadge)
                return Status.MissingRights;
            if (string.IsNullOrEmpty(app) || PermissionList.IndexOf(permission) < 0 || (permission & PermissionList.Asked) == 0 || what == null)
                return Status.InvalidArgument;
            var mayAsk = !string.IsNullOrEmpty(question);
            _lock.Enter();
            var status = StateNow(app, run, permission, what, isUsed: mayAsk, out var state);
            var name = app + "/" + PermissionList.NameAt(PermissionList.IndexOf(permission));
            var isAsking = _asking.Contains(name);
            var mustWait = status == Status.Ok && state == PermissionState.NotDecided && mayAsk && !isAsking && !_decisions.IsLoaded(app) && _mayWait();
            var isNew = status == Status.Ok && state == PermissionState.NotDecided && mayAsk && !isAsking && !mustWait;
            if (isNew)
                _asking.Add(name);
            _lock.Exit();
            if (status != Status.Ok)
                return status;
            if (state != PermissionState.NotDecided)
                return state != PermissionState.Refused ? Status.Ok : Status.MissingRights;
            if (!mayAsk)
                return Status.NotFound;
            // On a thread of its own: the owner may take two minutes.
            if (!isNew || _startThread(() => Question(app, name, run, permission, what, question)))
                return Status.WouldBlock;
            StopAsking(name);
            return Status.QuotaExceeded;
        }

        public Status EndRun(ulong run)
        {
            if (IpcServer.CallerBadge != IPermissions.ApiNativeBadge)
                return Status.MissingRights;
            _lock.Enter();
            for (var i = _answers.Count - 1; i >= 0; i--)
            {
                if (_answers[i].Run == run)
                    _answers.RemoveAt(i);
            }

            _lock.Exit();
            return Status.Ok;
        }

        public Status Watch(Notification changed)
        {
            var isAllowed = IpcServer.CallerBadge == IPermissions.ApiNativeBadge;
            var old = changed;
            if (isAllowed)
            {
                _lock.Enter();
                old = _watcher;
                _watcher = changed;
                _lock.Exit();
            }

            if (old.IsValid)
                old.Close();
            return isAllowed ? Status.Ok : Status.MissingRights;
        }

        public Status StateOf(string app, AppPermissions permission, string what, out PermissionState state)
        {
            state = PermissionState.NotDecided;
            if (IpcServer.CallerBadge != IPermissions.OwnerBadge)
                return Status.MissingRights;
            if (string.IsNullOrEmpty(app) || PermissionList.IndexOf(permission) < 0)
                return Status.InvalidArgument;
            _lock.Enter();
            var status = _decisions.Read(app, permission, out var decision);
            _lock.Exit();
            if (status == Status.Ok && !IsOver(decision))
                state = decision.For(what ?? string.Empty);
            return status;
        }

        public Status Decide(string app, AppPermissions permission, string what, PermissionState state)
        {
            if (IpcServer.CallerBadge != IPermissions.OwnerBadge)
                return Status.MissingRights;
            var index = PermissionList.IndexOf(permission);
            if (string.IsNullOrEmpty(app) || index < 0 || what == null || state is not (PermissionState.Allowed or PermissionState.Refused or PermissionState.NotDecided))
                return Status.InvalidArgument;
            // What is given on installation is there when nothing is decided. And a no from here is about all.
            var decision = state == PermissionState.Refused ? Decision.Refused(string.Empty)
                : state == PermissionState.Allowed && (permission & PermissionList.Asked) != 0 ? Decision.Allowed(what, _today()) : default;
            _lock.Enter();
            var status = _decisions.Write(app, permission, decision);
            for (var i = _answers.Count - 1; i >= 0; i--)
            {
                if (_answers[i].App == app && _answers[i].Permission == permission)
                    _answers.RemoveAt(i);
            }

            _lock.Exit();
            _audit("the owner set " + PermissionList.NameAt(index) + " of the app " + app + " to " + (state == PermissionState.Refused ? "refused" : state == PermissionState.Allowed ? "allowed"
                : "not decided") + (status == Status.Ok ? string.Empty : ", which could not be kept"));
            Tell();
            return status;
        }

        /// <summary>Something in Config is another now, perhaps as it was read from the disk.</summary>
        public void Tell()
        {
            _lock.Enter();
            var isGone = _watcher.IsValid && _watcher.Signal(ChangedBit) != Status.Ok;
            var old = _watcher;
            if (isGone)
                _watcher = default;
            _lock.Exit();
            if (isGone)
                old.Close();
        }

        // Under the lock: what counts for this run. One that is used is good for the time from today.
        private Status StateNow(string app, ulong run, AppPermissions permission, string what, bool isUsed, out PermissionState state)
        {
            state = PermissionState.NotDecided;
            var status = _decisions.Read(app, permission, out var decision);
            if (status != Status.Ok)
                return status;
            state = decision.For(what);
            if (state == PermissionState.Allowed && IsOver(decision))
            {
                _audit(PermissionList.NameAt(PermissionList.IndexOf(permission)) + " of the app " + app + " was not used for " + KeptDays.ToString() + " days, and is not allowed any more");
                _decisions.Write(app, permission, default);
                state = PermissionState.NotDecided;
            }

            if (state == PermissionState.Allowed && isUsed)
            {
                var today = _today();
                if (today != 0 && today != decision.Day)
                    _decisions.Write(app, permission, Decision.Allowed(what, today));
            }

            for (var i = 0; i < _answers.Count && state == PermissionState.NotDecided; i++)
            {
                var each = _answers[i];
                if (each.Run == run && each.App == app && each.Permission == permission && each.What == what)
                    state = each.State;
            }

            return status;
        }

        private bool IsOver(Decision decision)
        {
            if (decision.State != PermissionState.Allowed || decision.Day == 0)
                return false;
            var today = _today();
            return today != 0 && today > decision.Day + KeptDays;
        }

        private void Question(string app, string name, ulong run, AppPermissions permission, string what, string question)
        {
            var status = _prompt.Ask(question, out var answer);
            // Somebody else's question is there.
            if (status == Status.WouldBlock)
                Thread.Sleep(BusyMilliseconds);
            else
            {
                _lock.Enter();
                // The owner may have decided elsewhere while the question was there.
                if (StateNow(app, run, permission, what, isUsed: false, out var state) == Status.Ok && state == PermissionState.NotDecided)
                {
                    if (status == Status.Ok && answer == PromptAnswer.Yes)
                        _decisions.Write(app, permission, Decision.Allowed(what, _today()));
                    else if (status == Status.Ok && answer == PromptAnswer.No)
                        _decisions.Write(app, permission, Decision.Refused(what));
                    else
                        _answers.Add(new RunAnswer(app, run, permission, what, status == Status.Ok ? PermissionState.AllowedOnce : PermissionState.Refused));
                }

                _lock.Exit();
            }

            StopAsking(name);
        }

        private void StopAsking(string name)
        {
            _lock.Enter();
            _asking.Remove(name);
            _lock.Exit();
        }

        // What counts only until the app ends: "only this time", and a question without an answer.
        private sealed class RunAnswer
        {
            public RunAnswer(string app, ulong run, AppPermissions permission, string what, PermissionState state)
            {
                App = app;
                Run = run;
                Permission = permission;
                What = what;
                State = state;
            }

            public string App { get; }

            public ulong Run { get; }

            public AppPermissions Permission { get; }

            public string What { get; }

            public PermissionState State { get; }
        }
    }
}
