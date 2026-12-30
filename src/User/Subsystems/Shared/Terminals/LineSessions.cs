#nullable enable
using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Subsystems
{
    /// <summary>
    /// Who reads the lines that are typed at a terminal (#56): what is typed goes to the session that was opened last. Of Console, and of each Terminal window (#99). A session
    /// answers only the badge that opened it. For one thread at a time: its owner has a lock.
    /// </summary>
    internal sealed class LineSessions
    {
        /// <summary>What is signalled when a line waits.</summary>
        public const ulong ReadyBit = 1;

        private const int MaxSessions = 8;
        private const int SlotBits = 16;

        private readonly LineSession?[] _sessions = new LineSession?[MaxSessions];
        private ulong _count;

        /// <param name="ready">This one's from now on, or closed when that is not Ok.</param>
        /// <param name="replaces">Whether what this owner has open is over: it crashed and was started again.</param>
        public Status Open(ulong owner, Notification ready, bool replaces, out ulong session)
        {
            session = 0;
            if (replaces)
                End(owner);
            for (var i = 0; i < MaxSessions; i++)
            {
                if (_sessions[i] != null)
                    continue;
                _count++;
                session = (_count << SlotBits) | (uint)(i + 1);
                _sessions[i] = new LineSession(session, owner, ready);
                return Status.Ok;
            }

            ready.Close();
            return Status.QuotaExceeded;
        }

        /// <summary>The oldest line; <see cref="Status.WouldBlock"/> for none.</summary>
        public Status Read(ulong owner, ulong session, out string line)
        {
            line = string.Empty;
            var found = Find(owner, session);
            return found == null ? Status.InvalidArgument : found.TryTake(out line) ? Status.Ok : Status.WouldBlock;
        }

        public Status Close(ulong owner, ulong session)
        {
            var found = Find(owner, session);
            if (found == null)
                return Status.InvalidArgument;
            Drop(found);
            return Status.Ok;
        }

        /// <summary>Closes all that this one has open.</summary>
        public void End(ulong owner)
        {
            foreach (var each in _sessions)
            {
                if (each != null && each.Owner == owner)
                    Drop(each);
            }
        }

        /// <summary>Takes a typed character.</summary>
        /// <param name="isEchoed">Whether it did anything, and is to be shown.</param>
        /// <param name="line">The line that it ended, or null.</param>
        /// <returns>Who has that line now, and is to be signalled once the character is shown; else null.</returns>
        public LineSession? Type(char character, out bool isEchoed, out string? line)
        {
            var newest = Newest();
            line = newest?.Editor.Feed(character);
            isEchoed = newest != null && newest.Editor.Changed;
            if (line == null)
                return null;
            newest!.Add(line);
            return newest;
        }

        /// <summary>The owner of this one has ended without closing it (#216): the line is for the one before it.</summary>
        /// <returns>That one, or null when there is none.</returns>
        public LineSession? PassOn(LineSession from, string line)
        {
            Drop(from);
            var newest = Newest();
            newest?.Add(line);
            return newest;
        }

        // Unless somebody has closed it by now.
        private void Drop(LineSession session)
        {
            for (var i = 0; i < MaxSessions; i++)
            {
                if (_sessions[i] != session)
                    continue;
                _sessions[i] = null;
                session.Ready.Close();
            }
        }

        private LineSession? Newest()
        {
            LineSession? newest = null;
            foreach (var each in _sessions)
            {
                if (each != null && (newest == null || each.Id > newest.Id))
                    newest = each;
            }

            return newest;
        }

        private LineSession? Find(ulong owner, ulong session)
        {
            foreach (var each in _sessions)
            {
                if (each != null && each.Id == session && each.Owner == owner)
                    return each;
            }

            return null;
        }
    }

    /// <summary>One of <see cref="LineSessions"/>.</summary>
    internal sealed class LineSession
    {
        private const int MaxLines = 16;

        private readonly string?[] _lines = new string?[MaxLines];
        private int _head;
        private int _count;

        public LineSession(ulong id, ulong owner, Notification ready)
        {
            Id = id;
            Owner = owner;
            Ready = ready;
        }

        /// <summary>Larger than that of any opened before.</summary>
        public ulong Id { get; }

        public ulong Owner { get; }

        public Notification Ready { get; }

        public LineEditor Editor { get; } = new LineEditor();

        // A full queue drops its oldest line.
        public void Add(string line)
        {
            if (_count == MaxLines)
            {
                _head = (_head + 1) % MaxLines;
                _count--;
            }

            _lines[(_head + _count) % MaxLines] = line;
            _count++;
        }

        public bool TryTake(out string line)
        {
            line = string.Empty;
            if (_count == 0)
                return false;
            line = _lines[_head]!;
            _lines[_head] = null;
            _head = (_head + 1) % MaxLines;
            _count--;
            return true;
        }
    }
}
