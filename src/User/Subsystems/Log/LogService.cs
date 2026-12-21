using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.LogSubsystem
{
    /// <summary><see cref="ILog"/> (#60): the <see cref="LogBook"/> behind a lock, each call checked against the caller's badge.</summary>
    internal sealed class LogService : ILog
    {
        private static Lock s_lock;

        // Numbered from the boot time this instance started at (#60): a writer minted by a Log that was restarted names nothing here.
        private readonly LogBook _book = new LogBook((Clock.MonotonicNanoseconds >> 10) & ((1UL << 38) - 1));
        private readonly Endpoint _self;

        /// <param name="self">Log's own endpoint, with Duplicate, to badge each writer it mints.</param>
        public LogService(Endpoint self) => _self = self;

        public Status Write(LogLevel level, string message)
        {
            if (level == LogLevel.Audit || level == LogLevel.Crash || message == null)
                return Status.InvalidArgument;
            var now = Clock.MonotonicNanoseconds;
            s_lock.Enter();
            var writer = _book.WriterName(IpcServer.CallerBadge);
            if (writer != null)
                _book.Add(writer, level, now, message);
            s_lock.Exit();
            return writer == null ? Status.MissingRights : Status.Ok;
        }

        public Status Mint(string name, ulong flags, out Endpoint writer)
        {
            writer = default;
            s_lock.Enter();
            var badge = _book.Mint(IpcServer.CallerBadge, name ?? string.Empty, flags, out var error);
            s_lock.Exit();
            if (badge == 0)
            {
                Debug.Print("log: refused to mint " + name + ": " + error);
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
            s_lock.Enter();
            var writer = _book.WriterName(badge);
            var added = writer != null && _book.Audit(writer, now, message);
            s_lock.Exit();
            return added ? Status.Ok : writer == null ? Status.MissingRights : Status.QuotaExceeded;
        }

        public Status CrashReport(string component, string fault)
        {
            if (!LogBadges.Has(IpcServer.CallerBadge, LogBadges.Reporter) || component == null || fault == null)
                return Status.MissingRights;
            var now = Clock.MonotonicNanoseconds;
            s_lock.Enter();
            var report = _book.CrashReport(component, fault);
            _book.Add(component, LogLevel.Crash, now, report);
            s_lock.Exit();
            Debug.Print("log: " + report);
            return Status.Ok;
        }

        public Status Read(ulong index, out ulong number, out string stream, out LogLevel level, out ulong time, out string message)
        {
            number = time = 0;
            stream = message = string.Empty;
            level = LogLevel.Debug;
            if (!LogBadges.Has(IpcServer.CallerBadge, LogBadges.Reader))
                return Status.MissingRights;
            s_lock.Enter();
            var item = _book.Read(index);
            s_lock.Exit();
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
            s_lock.Enter();
            var intact = _book.VerifyAudit(out var held);
            s_lock.Exit();
            count = (ulong)held;
            return intact ? Status.Ok : Status.InvalidArgument;
        }

        /// <summary>The kernel's lines (#60), from the kernel log ring, into the <c>kernel</c> stream.</summary>
        public void AddKernelLine(string line)
        {
            var now = Clock.MonotonicNanoseconds;
            s_lock.Enter();
            _book.Add("kernel", LogLevel.Info, now, line);
            s_lock.Exit();
        }
    }
}
