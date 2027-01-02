using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.ProcessSubsystem
{
    /// <summary>
    /// Developer mode (#61, plan §21): Process holds every program's capability, so it is the one that asks the owner, and it
    /// gives the Debug subsystem nothing before a yes. Debug reads an untrusted line; it cannot skip the question.
    /// </summary>
    internal sealed partial class ProcessService
    {
        private const string Question = "Let a debugger on this machine's debug port read all logs, and start, read, change and stop apps until it restarts?";

        private readonly OwnerConsent _debugging;

        // Kept for Debug (#207): Process reads no logs.
        private Endpoint _logReader;

        public ProcessService() =>
            _debugging = new OwnerConsent(Question, yes => Audit(yes ? "developer mode: on until restart" : "developer mode: refused"));

        public Status UsePrompt(Endpoint console)
        {
            if (IpcServer.CallerBadge == IProcessService.InitBadge)
                return _debugging.UsePrompt(console);
            console.Close();
            return Status.MissingRights;
        }

        public Status EnableDebugging() => IpcServer.CallerBadge == IProcessService.DebugBadge ? _debugging.Request() : Status.MissingRights;

        public Status DebugApp(uint index, out ulong process, out string name)
        {
            process = 0;
            name = string.Empty;
            if (!MayDebug())
                return Status.MissingRights;
            s_lock.Enter();
            for (var i = 0; i < MaxEntries && process == 0; i++)
            {
                var entry = _entries[i];
                if (!IsRunningApp(entry) || index-- != 0)
                    continue;
                process = entry.Id;
                name = entry.Name;
            }

            s_lock.Exit();
            return process == 0 ? Status.NotFound : Status.Ok;
        }

        public Status DebugOpen(ulong process, out Capability handle, out ulong loadAddress, out ulong heldAt)
        {
            handle = default;
            loadAddress = heldAt = 0;
            if (!MayDebug())
                return Status.MissingRights;
            s_lock.Enter();
            var entry = FindApp(process);
            var status = entry == null ? Status.NotFound : entry.Debugged ? Status.AlreadyExists : Status.Ok;
            if (status == Status.Ok)
                handle = entry.Child.ForDebugging(out status);
            if (status == Status.Ok)
            {
                entry.Debugged = true;
                heldAt = entry.Options.IsHeld ? entry.Child.Entry : 0;
                entry.Options.IsHeld = false;           // whoever opens it now has to let it go
                loadAddress = entry.Child.LoadAddress;
            }

            s_lock.Exit();
            if (status != Status.Ok)
                return status;
            IpcServer.ReleaseAfterReply(handle.Handle);
            Audit("debugger opened app " + entry.Name);
            return Status.Ok;
        }

        public Status DebugStart(ulong spawn)
        {
            if (IpcServer.CallerBadge != IProcessService.ApiNativeBadge || !_debugging.IsGiven)
                return Status.MissingRights;
            s_lock.Enter();
            var entry = Find(spawn);
            var isPrepared = entry != null && entry.Child == null && !entry.Starting;
            if (isPrepared)
                entry.Options.IsHeld = true;
            s_lock.Exit();
            if (!isPrepared)
                return Status.InvalidArgument;
            Audit("debugger started app " + entry.Name);
            return Status.Ok;
        }

        public Status DebugClose(ulong process)
        {
            if (IpcServer.CallerBadge != IProcessService.DebugBadge)
                return Status.MissingRights;
            s_lock.Enter();
            var entry = FindApp(process);
            if (entry != null)
                entry.Debugged = false;
            s_lock.Exit();
            if (entry == null)
                return Status.NotFound;
            Audit("debugger let go of app " + entry.Name);
            return Status.Ok;
        }

        public Status DebugLog(out Endpoint reader)
        {
            reader = default;
            if (!MayDebug())
                return Status.MissingRights;
            if (!_logReader.IsValid)
                return Status.NotFound;
            reader = _logReader.Duplicate(Rights.Send | Rights.Transfer, out var status);
            if (status != Status.Ok)
                return status;
            IpcServer.ReleaseAfterReply(reader.Handle);
            Audit("debugger reads the logs");
            return Status.Ok;
        }

        private bool MayDebug() => IpcServer.CallerBadge == IProcessService.DebugBadge && _debugging.IsGiven;

        // Under the lock. ApiNative starts apps and nothing else, and nobody else starts them.
        private static bool IsRunningApp(Entry entry) =>
            entry != null && entry.Owner == IProcessService.ApiNativeBadge && entry.Child != null && !entry.Done;

        // Under the lock.
        private Entry FindApp(ulong id)
        {
            for (var i = 0; i < MaxEntries; i++)
            {
                if (IsRunningApp(_entries[i]) && _entries[i].Id == id)
                    return _entries[i];
            }

            return null;
        }

        private void Audit(string text)
        {
            Debug.Print(text);
            _log?.Audit(text);
        }
    }
}
