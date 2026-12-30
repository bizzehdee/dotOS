#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.FileSystemSubsystem
{
    /// <summary>
    /// The sessions there are (#75), by the badge of their capability. A badge is never used twice, also not by a FileSystem that follows
    /// this one, so an old capability never reaches another's file.
    /// </summary>
    internal sealed class SessionTable
    {
        public const int MaxSessions = 1280;
        public const int MaxForHolder = 256;

        /// <summary>For each app (#74) and for each other that is no admin (#78): as many as ApiNative has apps leave an admin's share free.</summary>
        public const int MaxForApp = 48;

        /// <summary>For each app, in the directory that apps share (#227), beside those.</summary>
        public const int MaxShared = 16;

        // Tells a session's badge from one that was given out from outside, whose bits are roles.
        private const ulong SessionBit = 1UL << 63;

        private readonly Dictionary<ulong, Session> _sessions = new Dictionary<ulong, Session>();
        private readonly Func<ulong> _clock;
        private Lock _lock = new Lock();
        private ulong _last;

        /// <param name="clock">Nanoseconds since the machine started.</param>
        public SessionTable(Func<ulong> clock) => _clock = clock;

        public int Count
        {
            get
            {
                _lock.Enter();
                var count = _sessions.Count;
                _lock.Exit();
                return count;
            }
        }

        /// <summary>
        /// The session of whoever calls with <paramref name="badge"/>, which stays until <see cref="Leave"/>: an admin's own is <c>/</c>, and with
        /// <see cref="ServiceRoles.AppData"/> it is <c>/Data</c>, for others their own (<see cref="SystemLayout.DirectoryOf"/>).
        /// <see cref="Status.PeerDied"/> for one that was closed or is not of this FileSystem, <see cref="Status.MissingRights"/> for a badge
        /// without a role.
        /// </summary>
        public Status Enter(ulong badge, out Session? session)
        {
            session = null;
            if ((badge & SessionBit) == 0)
            {
                var isAdmin = IsAdmin(badge);
                var directory = isAdmin ? null : SystemLayout.DirectoryOf(badge);
                var isReader = !isAdmin && ServiceRoles.Has(badge, ServiceRoles.FileReader);
                if (!isAdmin && directory == null && !isReader && !ServiceRoles.Has(badge, ServiceRoles.FileEditor) && !ServiceRoles.Has(badge, ServiceRoles.PickedFiles))
                    return Status.MissingRights;
                session = new Session(badge, badge, badge, null, isReader ? FileRights.Read : FileRights.Read | FileRights.Write);
                if (directory != null)
                    session.Set(directory, null, 0, isDirectory: true);
                return Status.Ok;
            }

            _lock.Enter();
            if (_sessions.TryGetValue(badge, out session))
                session.Users++;
            _lock.Exit();
            return session != null ? Status.Ok : Status.PeerDied;
        }

        /// <summary>Whether a badge is an admin's own. A session's is not, whatever its bits are: it can be passed on.</summary>
        public static bool IsAdmin(ulong badge) => (badge & SessionBit) == 0 && ServiceRoles.Has(badge, ServiceRoles.Admin);

        /// <summary>Whether it is a role's own directory, which nobody opened.</summary>
        public static bool IsRoot(Session session) => (session.Badge & SessionBit) == 0;

        public void Leave(Session session)
        {
            if ((session.Badge & SessionBit) == 0)
                return;
            _lock.Enter();
            session.Users--;
            var isOver = session.IsClosed && session.Users == 0;
            _lock.Exit();
            if (isOver)
                session.Volume?.Release(session.Node);
        }

        /// <summary>
        /// A new session opened through <paramref name="parent"/>, not yet to anything and in use by the caller, who sets it and leaves it,
        /// or closes it; null when there are too many, or the parent was closed.
        /// </summary>
        public Session? Add(Session parent, FileRights rights)
        {
            var isRoot = (parent.Badge & SessionBit) == 0;
            var isForApp = !IsAdmin(parent.Root);
            // What is opened with a badge for all apps is one app's directory, or its way to the shared one (#227), or what was picked for it (#186), and what is opened through that counts for it.
            var isAppsOwn = isRoot && isForApp && (ServiceRoles.Has(parent.Root, ServiceRoles.AppData) || ServiceRoles.Has(parent.Root, ServiceRoles.SharedFiles)
                || ServiceRoles.Has(parent.Root, ServiceRoles.PickedFiles));
            Session? session = null;
            _lock.Enter();
            var held = 0;
            foreach (var each in _sessions.Values)
                held += !isAppsOwn && each.Holder == parent.Holder ? 1 : 0;
            if (held < (!isForApp ? MaxForHolder : ServiceRoles.Has(parent.Root, ServiceRoles.SharedFiles) ? MaxShared : MaxForApp) && _sessions.Count < MaxSessions && !parent.IsClosed)
            {
                var now = _clock();
                _last = now > _last ? now : _last + 1;
                var badge = SessionBit | _last;
                session = new Session(badge, parent.Root, isAppsOwn ? badge : parent.Holder, isRoot ? null : parent, rights) { Users = 1 };
                _sessions.Add(session.Badge, session);
            }

            _lock.Exit();
            return session;
        }

        /// <summary>
        /// Ends <paramref name="session"/> and all that were opened through it; for a badge from outside, everything that was opened with it. A node that a
        /// call is still using goes when that call leaves.
        /// </summary>
        public void Close(Session session)
        {
            var isRoot = (session.Badge & SessionBit) == 0;
            var idle = new List<Session>();
            _lock.Enter();
            var all = new List<Session>();
            foreach (var each in _sessions.Values)
                all.Add(each);
            foreach (var each in all)
            {
                if (isRoot ? each.Root != session.Badge : !IsFrom(each, session))
                    continue;
                _sessions.Remove(each.Badge);
                each.IsClosed = true;
                if (each.Users == 0)
                    idle.Add(each);
            }

            _lock.Exit();
            foreach (var each in idle)
                each.Volume?.Release(each.Node);
        }

        private static bool IsFrom(Session session, Session ancestor)
        {
            for (Session? at = session; at != null; at = at.Parent)
            {
                if (at == ancestor)
                    return true;
            }

            return false;
        }
    }
}
