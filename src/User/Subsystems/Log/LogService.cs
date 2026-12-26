using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Subsystems;
using DotKernel.User.Runtime;

namespace DotKernel.LogSubsystem
{
    /// <summary><see cref="ILog"/> (#60): the <see cref="LogBook"/> behind a lock, each call checked against the caller's badge.</summary>
    internal sealed class LogService : ILog
    {
        private const ulong FinishedBit = 1;

        // Events are written together this often; audit records and crash reports at once.
        private const ulong IdleNanoseconds = 1_000_000_000;

        // Numbered from the boot time this instance started at (#60): a writer minted by a Log that was restarted names nothing here.
        private readonly LogBook _book = new LogBook((Clock.MonotonicNanoseconds >> 10) & ((1UL << 38) - 1));
        private readonly Endpoint _self;
        private readonly DiskThread _disk;

        /// <param name="self">Log's own endpoint, with Duplicate, to badge each writer it mints.</param>
        /// <param name="files">Log's own directory (#78); none keeps everything in memory.</param>
        public LogService(Endpoint self, Endpoint files)
        {
            _self = self;
            if (!files.IsValid)
                return;
            var disk = new LogDisk(_book);
            _disk = new DiskThread(files, disk.Work, () => disk.HasWork, IdleNanoseconds);
            _disk.Start();
        }

        public Status Write(LogLevel level, string message)
        {
            if (level == LogLevel.Audit || level == LogLevel.Crash || message == null)
                return Status.InvalidArgument;
            var now = Clock.MonotonicNanoseconds;
            _book.Enter();
            var writer = _book.WriterName(IpcServer.CallerBadge);
            if (writer != null)
                _book.Add(writer, level, now, message);
            _book.Exit();
            return writer == null ? Status.MissingRights : Status.Ok;
        }

        public Status Mint(string name, ulong flags, out Endpoint writer)
        {
            writer = default;
            _book.Enter();
            var badge = _book.Mint(IpcServer.CallerBadge, name ?? string.Empty, flags, out var error);
            _book.Exit();
            if (badge == 0)
            {
                Debug.Print("refused to mint " + name + ": " + error);
                return Status.MissingRights;
            }

            writer = _self.ForSharing(badge, out var status);       // with Duplicate: a supervisor hands copies on
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(writer.Handle);
            return status;
        }

        public Status Audit(string message)
        {
            var badge = IpcServer.CallerBadge;
            if (!LogBadges.Has(badge, LogBadges.Auditor) || message == null)
                return Status.MissingRights;
            var now = Clock.MonotonicNanoseconds;
            _book.Enter();
            var writer = _book.WriterName(badge);
            var added = writer != null && _book.Audit(writer, now, message);
            _book.Exit();
            _disk?.Wake();
            return added ? Status.Ok : writer == null ? Status.MissingRights : Status.QuotaExceeded;
        }

        public Status CrashReport(string component, string fault)
        {
            if (!LogBadges.Has(IpcServer.CallerBadge, LogBadges.Reporter) || component == null || fault == null)
                return Status.MissingRights;
            var now = Clock.MonotonicNanoseconds;
            _book.Enter();
            var report = _book.CrashReport(component, fault);
            _book.Add(component, LogLevel.Crash, now, report);
            _book.Exit();
            Debug.Print("" + report);
            _disk?.Wake();
            return Status.Ok;
        }

        public Status Read(ulong index, out ulong number, out string stream, out LogLevel level, out ulong time, out string message)
        {
            number = time = 0;
            stream = message = string.Empty;
            level = LogLevel.Debug;
            if (!LogBadges.Has(IpcServer.CallerBadge, LogBadges.Reader))
                return Status.MissingRights;
            _book.Enter();
            var item = _book.Read(index);
            _book.Exit();
            if (item == null)
                return Status.NotFound;
            number = item.Number;
            stream = item.Stream;
            level = item.Level;
            time = item.Time;
            message = item.Message;
            return Status.Ok;
        }

        public Status VerifyAudit(out ulong count)
        {
            count = 0;
            if (!LogBadges.Has(IpcServer.CallerBadge, LogBadges.Reader))
                return Status.MissingRights;
            _book.Enter();
            var intact = _book.VerifyAudit(out var held);
            _book.Exit();
            count = (ulong)held;
            return intact ? Status.Ok : Status.InvalidArgument;
        }

        public Status Finish(Notification done)
        {
            if (!LogBadges.Has(IpcServer.CallerBadge, LogBadges.SystemDelegator))
            {
                done.Close();
                return Status.MissingRights;
            }

            if (_disk == null)
            {
                done.Signal(FinishedBit);
                done.Close();
            }

            _disk?.Finish(done);
            return Status.Ok;
        }

        /// <summary>The kernel's lines (#60), from the kernel log ring, into the <c>kernel</c> stream.</summary>
        public void AddKernelLine(string line)
        {
            var now = Clock.MonotonicNanoseconds;
            _book.Enter();
            _book.Add("kernel", LogLevel.Info, now, line);
            _book.Exit();
        }
    }
}
