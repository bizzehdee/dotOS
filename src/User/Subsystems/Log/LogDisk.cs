#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;
using DotKernel.Subsystems;
using DotKernel.User.Runtime;

namespace DotKernel.LogSubsystem
{
    /// <summary>
    /// The <see cref="LogBook"/> on disk (#78, plan §14.3), as text: <c>events-000001.log</c> and on, a new one when one is full and the oldest removed;
    /// the same for <c>audit-*.log</c>, whose records are chained by hashes; and a <c>crash-*.txt</c> for each crash report. For one thread alone,
    /// which does not hold the book while it waits. Pure: tested on the host.
    /// </summary>
    internal sealed class LogDisk
    {
        public const int MaxFileBytes = 1024 * 1024;
        public const int MaxEventFiles = 8;
        public const int MaxAuditFiles = 16;
        public const int MaxCrashFiles = 32;

        public const string AuditHeader = "dotkernel-audit 1 ";

        private const string Events = "events-";
        private const string Audit = "audit-";
        private const string Crash = "crash-";
        private const string LogEnd = ".log";
        private const string CrashEnd = ".txt";
        private const int Digits = 6;
        private const int BatchBytes = 32 * 1024;
        private const int ReadBytes = 32 * 1024;
        private const int HashDigits = 2 * Sha256.HashBytes;

        private static readonly string[] Levels = { "debug", "info", "warning", "error", "audit", "crash" };

        private readonly LogBook _book;
        private bool _isOpen;               // the numbers below are what is on disk
        private bool _hasBegun;
        private int _eventFile;
        private int _auditFile;
        private int _crashFile;
        private ulong _eventBytes;
        private ulong _auditBytes;
        private byte[] _chain = new byte[Sha256.HashBytes];
        private ulong _next;

        public LogDisk(LogBook book) => _book = book;

        public bool HasWork
        {
            get
            {
                _book.Enter();
                var has = !_isOpen || _next < _book.Next || _book.AuditToStore() != null;
                _book.Exit();
                return has;
            }
        }

        /// <summary>Writes all that is not on disk yet, until there is nothing left or something fails. Audit records are flushed.</summary>
        public Status Work(OpenedDirectory directory)
        {
            var status = _isOpen ? Status.Ok : Open(directory);
            if (status == Status.Ok)
                status = WriteAudit(directory);
            if (status == Status.Ok)
                status = WriteEvents(directory);
            // After a failure nobody knows how much of it is there.
            _isOpen = status == Status.Ok;
            return status;
        }

        /// <summary>An audit record's line: the hash over the one before and the record, and the record.</summary>
        public static byte[] AuditLine(byte[] chain, string record, out byte[] next)
        {
            next = Next(chain, new ByteText().Add(record).Bytes);
            return new ByteText().Add(Encodings.ToHex(next) + " ").Add(record).EndLine().ToArray();
        }

        private static byte[] Next(byte[] chain, ReadOnlySpan<byte> record)
        {
            var hasher = new Sha256Hasher();
            hasher.Append(chain);
            hasher.Append(record);
            return hasher.Finish();
        }

        // What is there from before, and that the last lines are whole.
        private Status Open(OpenedDirectory directory)
        {
            _eventFile = _auditFile = _crashFile = 0;
            ulong position = 0;
            Status status;
            while ((status = directory.Next(ref position, out var entry)) == Status.Ok)
            {
                _eventFile = Larger(_eventFile, NumberOf(entry.Name, Events, LogEnd));
                _auditFile = Larger(_auditFile, NumberOf(entry.Name, Audit, LogEnd));
                _crashFile = Larger(_crashFile, NumberOf(entry.Name, Crash, CrashEnd));
            }

            if (status != Status.NotFound)
                return status;
            status = OpenEvents(directory);
            return status == Status.Ok ? OpenAudit(directory) : status;
        }

        private Status OpenEvents(OpenedDirectory directory)
        {
            _eventBytes = 0;
            if (_eventFile == 0)
                return StartFile(directory, Events, ref _eventFile, MaxEventFiles, ref _eventBytes);
            var status = directory.OpenFile(NameOf(Events, _eventFile, LogEnd), FileRights.Read | FileRights.Write, FileCreation.IfMissing, out var file);
            if (status != Status.Ok)
                return status;
            status = file.Length(out _eventBytes);
            if (status == Status.Ok && _eventBytes != 0)
            {
                var last = new byte[1];
                file.Seek(_eventBytes - 1);
                status = file.Read(last, out var read);
                if (status == Status.Ok && (read != 1 || last[0] != '\n'))
                {
                    status = file.Append(new[] { (byte)'\n' });
                    _eventBytes++;
                }
            }

            file.Close();
            return status;
        }

        // The chain goes on from the last file's last whole record.
        private Status OpenAudit(OpenedDirectory directory)
        {
            _auditBytes = 0;
            _chain = new byte[Sha256.HashBytes];
            while (_auditFile != 0)
            {
                var status = directory.OpenFile(NameOf(Audit, _auditFile, LogEnd), FileRights.Read | FileRights.Write, FileCreation.Never, out var file);
                if (status == Status.NotFound)
                {
                    _auditFile--;
                    continue;
                }

                if (status != Status.Ok)
                    return status;
                status = Check(file, out var whole, out var isRight, out var hasHeader);
                if (status == Status.Ok && isRight && hasHeader)
                {
                    status = file.SetLength(whole);
                    _auditBytes = whole;
                    file.Close();
                    return status;
                }

                file.Close();
                if (status != Status.Ok)
                    return status;
                if (!isRight)
                {
                    // It stays for somebody to look at.
                    var broken = NameOf(Audit, _auditFile, LogEnd);
                    _chain = new byte[Sha256.HashBytes];
                    Debug.Print("the audit log does not hold: " + broken + " was changed after byte " + whole.ToString());
                    status = StartAuditFile(directory);
                    return status == Status.Ok ? AppendAudit(directory, "0|0|system.log|a new chain begins: " + broken + " does not hold after byte " + whole.ToString()) : status;
                }

                // The power went before it had a first line; the one before it has the chain's end.
                status = directory.Remove(NameOf(Audit, _auditFile, LogEnd));
                if (status != Status.Ok)
                    return status;
                _auditFile--;
            }

            return StartAuditFile(directory);
        }

        // Up to where the lines are whole, and whether each of them has the hash it must have; `_chain` is the last one's.
        private Status Check(OpenedFile file, out ulong whole, out bool isRight, out bool hasHeader)
        {
            whole = 0;
            isRight = true;
            hasHeader = false;
            var buffer = new byte[ReadBytes + BatchBytes];
            var held = 0;
            while (isRight)
            {
                var status = file.Read(new Span<byte>(buffer).Slice(held, ReadBytes), out var read);
                if (status != Status.Ok)
                    return status;
                held += read;
                var start = 0;
                for (var i = 0; i < held && isRight; i++)
                {
                    if (buffer[i] != '\n')
                        continue;
                    isRight = IsRight(new ReadOnlySpan<byte>(buffer).Slice(start, i - start), ref hasHeader);
                    if (!isRight)
                        break;
                    whole += (ulong)(i + 1 - start);
                    start = i + 1;
                }

                if (read < ReadBytes)
                    return Status.Ok;
                held -= start;
                // No record is that long.
                if (held > BatchBytes)
                    isRight = false;
                else
                    new ReadOnlySpan<byte>(buffer).Slice(start, held).CopyTo(buffer);
            }

            return Status.Ok;
        }

        private bool IsRight(ReadOnlySpan<byte> line, ref bool hasHeader)
        {
            if (!hasHeader)
            {
                if (line.Length != AuditHeader.Length + HashDigits || ByteText.Read(line.Slice(0, AuditHeader.Length)) != AuditHeader
                    || !TryReadHash(line.Slice(AuditHeader.Length), out var before))
                    return false;
                _chain = before;
                hasHeader = true;
                return true;
            }

            if (line.Length <= HashDigits || line[HashDigits] != ' ' || !TryReadHash(line.Slice(0, HashDigits), out var hash))
                return false;
            var next = Next(_chain, line.Slice(HashDigits + 1));
            if (!ConstantTime.AreEqual(next, hash))
                return false;
            _chain = next;
            return true;
        }

        // All that wait with one flush (#173): a flush can take long, and after a boot there are dozens.
        private Status WriteAudit(OpenedDirectory directory)
        {
            while (true)
            {
                var status = _auditBytes >= MaxFileBytes ? StartAuditFile(directory) : Status.Ok;
                if (status != Status.Ok)
                    return status;
                var text = new ByteText();
                var chain = _chain;
                var count = 0;
                while (text.Length < BatchBytes)
                {
                    _book.Enter();
                    var record = _book.AuditToStore(count);
                    _book.Exit();
                    if (record == null)
                        break;
                    text.AddMade(AuditLine(chain, record, out chain));
                    count++;
                }

                if (count == 0)
                    return Status.Ok;
                status = Append(directory, NameOf(Audit, _auditFile, LogEnd), text.Bytes, ref _auditBytes, flush: true);
                if (status != Status.Ok)
                    return status;
                _chain = chain;
                _book.Enter();
                _book.AuditStored(count);
                _book.Exit();
            }
        }

        private Status StartAuditFile(OpenedDirectory directory)
        {
            var status = StartFile(directory, Audit, ref _auditFile, MaxAuditFiles, ref _auditBytes);
            return status == Status.Ok
                ? Append(directory, NameOf(Audit, _auditFile, LogEnd), new ByteText().Add(AuditHeader + Encodings.ToHex(_chain)).EndLine().Bytes, ref _auditBytes, flush: true)
                : status;
        }

        private Status AppendAudit(OpenedDirectory directory, string record)
        {
            var status = Append(directory, NameOf(Audit, _auditFile, LogEnd), AuditLine(_chain, record, out var next), ref _auditBytes, flush: true);
            if (status == Status.Ok)
                _chain = next;
            return status;
        }

        private Status WriteEvents(OpenedDirectory directory)
        {
            while (true)
            {
                var text = new ByteText();
                string? crash = null;
                if (!_hasBegun)
                    text.Add("0|info|system.log|the log begins here").EndLine();
                _book.Enter();
                var next = _next;
                if (next < _book.Oldest)
                {
                    text.Add("0|warning|system.log|" + (_book.Oldest - next).ToString() + " events were lost before they could be written").EndLine();
                    next = _book.Oldest;
                }

                while (next < _book.Next && text.Length < BatchBytes && crash == null)
                {
                    var item = _book.Read(next++)!;
                    text.Add(item.Time.ToString() + "|" + Levels[(int)item.Level] + "|" + item.Stream + "|" + item.Message).EndLine();
                    if (item.Level == LogLevel.Crash)
                        crash = item.Message;
                }

                _book.Exit();
                if (text.Length == 0)
                    return Status.Ok;
                var status = _eventBytes >= MaxFileBytes ? StartFile(directory, Events, ref _eventFile, MaxEventFiles, ref _eventBytes) : Status.Ok;
                if (status == Status.Ok)
                    status = Append(directory, NameOf(Events, _eventFile, LogEnd), text.Bytes, ref _eventBytes, flush: false);
                if (status == Status.Ok && crash != null)
                    status = WriteCrash(directory, crash);
                if (status != Status.Ok)
                    return status;
                _hasBegun = true;
                _next = next;
            }
        }

        // A file of its own, a line for each of the report's.
        private Status WriteCrash(OpenedDirectory directory, string report)
        {
            ulong length = 0;
            var status = StartFile(directory, Crash, ref _crashFile, MaxCrashFiles, ref length);
            if (status != Status.Ok)
                return status;
            var text = new ByteText();
            foreach (var line in report.Split('\n'))
                text.Add(line).EndLine();
            return Append(directory, NameOf(Crash, _crashFile, CrashEnd), text.Bytes, ref length, flush: true);
        }

        // The next number, whose file is made when it is written to, and the one goes that is then too many.
        private static Status StartFile(OpenedDirectory directory, string kind, ref int number, int most, ref ulong length)
        {
            var end = kind == Crash ? CrashEnd : LogEnd;
            if (number + 1 > most)
            {
                var status = directory.Remove(NameOf(kind, number + 1 - most, end));
                if (status != Status.Ok && status != Status.NotFound)
                    return status;
            }

            number++;
            length = 0;
            return Status.Ok;
        }

        private static Status Append(OpenedDirectory directory, string name, ReadOnlySpan<byte> text, ref ulong length, bool flush)
        {
            var status = directory.OpenFile(name, FileRights.Write, FileCreation.IfMissing, out var file);
            if (status != Status.Ok)
                return status;
            status = file.Append(text);
            if (status == Status.Ok && flush)
                status = file.Flush();
            file.Close();
            if (status == Status.Ok)
                length += (ulong)text.Length;
            return status;
        }

        private static bool TryReadHash(ReadOnlySpan<byte> digits, out byte[] hash)
        {
            hash = new byte[Sha256.HashBytes];
            for (var i = 0; i < HashDigits; i++)
            {
                int digit = digits[i];
                var value = digit is >= '0' and <= '9' ? digit - '0' : digit is >= 'a' and <= 'f' ? digit - 'a' + 10 : -1;
                if (value < 0)
                    return false;
                hash[i / 2] = (byte)(hash[i / 2] << 4 | value);
            }

            return true;
        }

        private static string NameOf(string kind, int number, string end)
        {
            var digits = number.ToString();
            while (digits.Length < Digits)
                digits = "0" + digits;
            return kind + digits + end;
        }

        // 0 for a name that is not of this kind.
        private static int NumberOf(string name, string kind, string end)
        {
            if (name.Length != kind.Length + Digits + end.Length || !name.StartsWith(kind) || !name.EndsWith(end))
                return 0;
            var number = 0;
            for (var i = kind.Length; i < kind.Length + Digits; i++)
            {
                if (name[i] is < '0' or > '9')
                    return 0;
                number = number * 10 + (name[i] - '0');
            }

            return number;
        }

        private static int Larger(int a, int b) => a > b ? a : b;
    }
}
