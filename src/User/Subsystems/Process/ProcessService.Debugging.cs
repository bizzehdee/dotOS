using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ProcessSubsystem
{
    /// <summary>
    /// Developer mode (#61, plan §21): Process holds every program's capability, so it is the one that asks the owner, and it
    /// gives the Debug subsystem nothing before a yes. Debug reads an untrusted line; it cannot skip the question.
    /// </summary>
    internal sealed partial class ProcessService
    {
        private const string Question = "Let a debugger on this machine's debug port read and stop apps until it restarts?";

        private ConsoleProxy _prompt;
        private Consent _consent;

        private enum Consent
        {
            NotAsked,
            Asking,
            Given,
            Refused,
        }

        public Status UsePrompt(Endpoint console)
        {
            if (IpcServer.CallerBadge != IProcessService.InitBadge || _prompt != null)
            {
                console.Close();
                return Status.MissingRights;
            }

            _prompt = new ConsoleProxy(console);
            return Status.Ok;
        }

        public Status EnableDebugging()
        {
            if (IpcServer.CallerBadge != IProcessService.DebugBadge)
                return Status.MissingRights;
            s_lock.Enter();
            var ask = _consent == Consent.NotAsked && _prompt != null;
            if (ask)
                _consent = Consent.Asking;
            var consent = _consent;
            s_lock.Exit();
            if (!ask)
                return consent == Consent.Given ? Status.Ok : consent == Consent.Asking ? Status.WouldBlock : Status.MissingRights;

            // On a thread of its own: the owner may take two minutes, and Console may need Process to be restarted meanwhile.
            if (Thread.Start(Ask) != null)
                return Status.WouldBlock;
            s_lock.Enter();
            _consent = Consent.NotAsked;
            s_lock.Exit();
            return Status.QuotaExceeded;
        }

        // Anything but a clear yes is a no.
        private void Ask()
        {
            var status = _prompt.Prompt(Question, out var yes);
            var given = status == Status.Ok && yes;
            s_lock.Enter();
            _consent = given ? Consent.Given : Consent.Refused;
            s_lock.Exit();
            Audit(given ? "developer mode: on until restart" : "developer mode: refused");
        }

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

        public Status DebugOpen(ulong process, out Capability handle)
        {
            handle = default;
            if (!MayDebug())
                return Status.MissingRights;
            s_lock.Enter();
            var entry = FindApp(process);
            var status = entry == null ? Status.NotFound : entry.Debugged ? Status.AlreadyExists : Status.Ok;
            if (status == Status.Ok)
                handle = entry.Child.ForDebugging(out status);
            if (status == Status.Ok)
                entry.Debugged = true;
            s_lock.Exit();
            if (status != Status.Ok)
                return status;
            IpcServer.ReleaseAfterReply(handle.Handle);
            Audit("debugger opened app " + entry.Name);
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

        private bool MayDebug()
        {
            s_lock.Enter();
            var given = _consent == Consent.Given;
            s_lock.Exit();
            return given && IpcServer.CallerBadge == IProcessService.DebugBadge;
        }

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
