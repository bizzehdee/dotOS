#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Crypto;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.LogSubsystem
{
    /// <summary>One event (#60).</summary>
    internal sealed class LogEvent
    {
        public LogEvent(ulong number, string stream, LogLevel level, ulong time, string message)
        {
            Number = number;
            Stream = stream;
            Level = level;
            Time = time;
            Message = message;
        }

        public ulong Number { get; }

        public string Stream { get; }

        public LogLevel Level { get; }

        /// <summary>Monotonic nanoseconds since boot.</summary>
        public ulong Time { get; }

        public string Message { get; }
    }

    /// <summary>
    /// The Log subsystem's memory (#60): the newest <see cref="Capacity"/> events, numbered from 0; the writers Log minted,
    /// each under a name its minter's prefix allows; and the audit stream, chained with SHA-256 so a changed or dropped event
    /// is found. Everything between <see cref="Enter"/> and <see cref="Exit"/>. Pure: tested on the host.
    /// </summary>
    internal sealed class LogBook
    {
        public const int Capacity = 2048;
        public const int MaxWriters = 1024;
        public const int MaxAudit = 4096;
        public const int MaxMessage = 1024;
        public const int CrashLines = 8;

        private readonly LogEvent?[] _events = new LogEvent?[Capacity];
        private readonly string[] _writers = new string[MaxWriters];
        private readonly List<string> _audit = new List<string>();
        private readonly List<byte[]> _chain = new List<byte[]>();
        private byte[] _chainBefore = new byte[32];     // the hash of the last audit record that went out of memory
        private int _audited;                           // how many went
        private int _auditStored;                       // how many are on disk (#78)
        private readonly ulong _firstWriter;
        private ulong _next;
        private int _writerCount;
        private Lock _lock = new Lock();

        /// <param name="firstWriter">
        /// The number before the first writer's (below 2^38): a restarted Log starts from another, so a badge an earlier Log
        /// minted names no writer here.
        /// </param>
        public LogBook(ulong firstWriter = 0) => _firstWriter = firstWriter;

        public void Enter() => _lock.Enter();

        public void Exit() => _lock.Exit();

        /// <summary>The number the next event gets.</summary>
        public ulong Next => _next;

        /// <summary>The oldest event still kept.</summary>
        public ulong Oldest => _next > Capacity ? _next - Capacity : 0;

        public ulong Add(string stream, LogLevel level, ulong time, string message)
        {
            if (message.Length > MaxMessage)
                message = message.Substring(0, MaxMessage);
            var number = _next++;
            _events[number % Capacity] = new LogEvent(number, stream, level, time, message);
            return number;
        }

        /// <summary>The event numbered <paramref name="index"/>, or the oldest kept if it was dropped; null past the newest.</summary>
        public LogEvent? Read(ulong index)
        {
            if (index < Oldest)
                index = Oldest;
            return index >= _next ? null : _events[index % Capacity];
        }

        /// <summary>The newest <paramref name="count"/> messages of <paramref name="stream"/>, oldest first.</summary>
        public string[] Last(string stream, int count)
        {
            var found = new List<string>();
            for (var number = _next; number > Oldest && found.Count < count; number--)
            {
                var item = _events[(number - 1) % Capacity];
                if (item != null && item.Stream == stream && item.Level != LogLevel.Crash)
                    found.Add(item.Message);
            }

            var lines = new string[found.Count];
            for (var i = 0; i < lines.Length; i++)
                lines[i] = found[found.Count - 1 - i];
            return lines;
        }

        /// <summary>
        /// Mints a writer for <paramref name="name"/> for a caller with badge <paramref name="caller"/>: its badge, or 0 with
        /// <paramref name="error"/> when the caller may not (it is no delegator, the name is outside its prefix, or it asks for
        /// flags only Init may give).
        /// </summary>
        public ulong Mint(ulong caller, string name, ulong flags, out string error)
        {
            error = string.Empty;
            var prefix = LogBadges.Has(caller, LogBadges.SystemDelegator) ? "system."
                : LogBadges.Has(caller, LogBadges.AppDelegator) ? "app."
                : LogBadges.Has(caller, LogBadges.DriverDelegator) ? "driver."
                : null;
            if (prefix == null)
                return Refuse("only a delegator may mint", out error);
            if (!ValidName(name, prefix))
                return Refuse("'" + name + "' is not a name under '" + prefix + "'", out error);
            if ((flags & ~LogBadges.Flags) != 0 || (flags != 0 && prefix != "system."))
                return Refuse("only Init may give a writer flags", out error);
            // One slot a name (#154), however often its app starts: the slot is only the name, and the flags are in each badge.
            var slot = 1;
            while (slot <= _writerCount && _writers[slot] != name)
                slot++;
            if (slot == MaxWriters)
                return Refuse("no room for another writer", out error);
            if (slot > _writerCount)
                _writers[_writerCount = slot] = name;
            return (_firstWriter + (ulong)(uint)slot) | flags;
        }

        /// <summary>The writer's name for <paramref name="badge"/>; null when it is no writer.</summary>
        public string? WriterName(ulong badge)
        {
            var number = badge & LogBadges.WriterMask;
            return number <= _firstWriter || number > _firstWriter + (ulong)(uint)_writerCount ? null : _writers[number - _firstWriter];
        }

        /// <summary>Appends to the audit stream (and as an event in it); the record chained is "number|time|writer|message".</summary>
        public bool Audit(string writer, ulong time, string message)
        {
            // Only one that is on disk may go.
            if (_audit.Count == MaxAudit)
            {
                if (_auditStored <= _audited)
                    return false;
                _chainBefore = _chain[0];
                _audit.RemoveAt(0);
                _chain.RemoveAt(0);
                _audited++;
            }

            var number = Add("audit", LogLevel.Audit, time, writer + ": " + message);
            var record = number.ToString() + "|" + time.ToString() + "|" + writer + "|" + message;
            _audit.Add(record);
            _chain.Add(Chain(_chain.Count == 0 ? _chainBefore : _chain[_chain.Count - 1], record));
            return true;
        }

        /// <summary>The oldest audit record that is not on disk yet, or the one so many after it; null when there is none.</summary>
        public string? AuditToStore(int after = 0) =>
            _auditStored + after < _audited + _audit.Count ? _audit[_auditStored + after - _audited] : null;

        /// <summary>The oldest so many of them are on disk.</summary>
        public void AuditStored(int count) => _auditStored += count;

        /// <summary>Whether every audit record in memory still hashes to the chain; how many there were in all.</summary>
        public bool VerifyAudit(out int count)
        {
            count = _audited + _audit.Count;
            var previous = _chainBefore;
            for (var i = 0; i < _audit.Count; i++)
            {
                var hash = Chain(previous, _audit[i]);
                if (!Same(hash, _chain[i]))
                    return false;
                previous = hash;
            }

            return true;
        }

        /// <summary>For the host tests: alters an audit record as tampering would.</summary>
        public void TamperForTest(int index, string record) => _audit[index] = record;

        /// <summary>A crash report's text: the fault, then the component's last lines.</summary>
        public string CrashReport(string component, string fault)
        {
            var lines = Last(component, CrashLines);
            var text = "crash of " + component + ": " + fault;
            for (var i = 0; i < lines.Length; i++)
                text += "\n  " + lines[i];
            return lines.Length == 0 ? text + "\n  (no lines logged)" : text;
        }

        // 1-64 of the characters a program name may have (build.sh: letters, digits, '-', '_' and '.'), starting with the prefix.
        private static bool ValidName(string name, string prefix)
        {
            if (name.Length <= prefix.Length || name.Length > 64 || !name.StartsWith(prefix))
                return false;
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.'))
                    return false;
            }

            return true;
        }

        private static byte[] Chain(byte[] previous, string record)
        {
            // The record as bytes: characters outside ASCII as '?', as the console shows them.
            var bytes = new byte[previous.Length + record.Length];
            for (var i = 0; i < previous.Length; i++)
                bytes[i] = previous[i];
            for (var i = 0; i < record.Length; i++)
                bytes[previous.Length + i] = record[i] < 0x80 ? (byte)record[i] : (byte)'?';
            return Sha256.Hash(bytes);
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
                return false;
            var difference = 0;
            for (var i = 0; i < a.Length; i++)
                difference |= a[i] ^ b[i];
            return difference == 0;
        }

        private static ulong Refuse(string text, out string error)
        {
            error = text;
            return 0;
        }
    }
}
