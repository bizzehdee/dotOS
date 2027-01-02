using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// The Log and Config tests (#60, the log-config scenario), with Init as Log's reader and Config's system delegator:
    /// - log-app's lines are recorded under app.log-app, and its setting changes when Init sets it;
    /// - a delegator cannot mint outside its prefix;
    /// - the audit stream holds tampered-app's and greedy-app's refusals and the prompt's answer, and its chain verifies;
    /// - crash-app-plain's crash report names the fault and quotes its last line;
    /// - the kernel stream holds the kernel's boot lines;
    /// - Input's keymap follows its setting;
    /// - the trusted prompt takes a typed answer that no session sees, and Console strips its marker from other writes.
    /// </summary>
    internal static class LogConfigTests
    {
        private const ulong WaitNanoseconds = 30_000_000_000;
        private const ulong EndedBit = 1;

        public static bool Run(ProcessServiceProxy process, NativeApiProxy api, Endpoint logEndpoint, Endpoint inputEndpoint, Endpoint consoleEndpoint)
        {
            var log = SystemLog.Log;
            var config = SystemLog.Config;
            if (api == null || log == null || config == null)
                return Check(false, "Log, Config or ApiNative is missing");

            // log-app: its line under its own name, then a setting Init changes.
            var ended = Notification.Create(out _);
            var ok = Check(api.StartApp("log-app", string.Empty, ended, out var app) == Status.Ok, "log-app did not start");
            ok &= Check(Eventually(() => Has(log, "app.log-app", "greeting is hello")), "log-app's line is not under app.log-app");
            ok &= Check(config.SetFor("app.log-app", "greeting", "hi") == Status.Ok, "Init could not set log-app's greeting");
            ok &= Check(Ended(ended) && api.AppExitStatus(app, out var code) == Status.Ok && code == 0, "log-app failed");
            ok &= Check(Has(log, "app.log-app", "greeting changed to hi"), "log-app did not see its greeting change");
            ok &= Check(config.SetFor("app.log-app", "count", "many") == Status.InvalidArgument, "a setting took a value of the wrong type");

            // Minting: a delegator only under its own prefix.
            var appDelegator = new LogProxy(logEndpoint.ForSending(LogBadges.AppDelegator, out _));
            ok &= Check(appDelegator.Mint("system.evil", 0, out _) == Status.MissingRights, "an app delegator minted outside app.");
            ok &= Check(appDelegator.Mint("app.flagged", LogBadges.Auditor, out _) == Status.MissingRights, "an app delegator gave a writer a flag");

            ok &= Check(OneNameNeedsOneWriter(appDelegator, log), "one app's writers used up Log's room");

            // Audit: refusals, then the prompt, then the chain.
            ok &= Check(api.StartApp("tampered-app", string.Empty, Notification.Create(out _), out _) == Status.MissingRights, "tampered-app started");
            ok &= Check(api.StartApp("greedy-app", string.Empty, Notification.Create(out _), out _) == Status.MissingRights, "greedy-app started");
            ok &= Prompt(inputEndpoint, consoleEndpoint);
            ok &= Check(Eventually(() => Has(log, "audit", "refused to start app tampered-app")), "the audit stream lacks tampered-app's refusal");
            ok &= Check(Has(log, "audit", "refused app greedy-app by policy"), "the audit stream lacks greedy-app's refusal");
            ok &= Check(Has(log, "audit", "trusted prompt: Enable the test setting? answered yes"), "the audit stream lacks the prompt's answer");
            ok &= Check(log.VerifyAudit(out var audited) == Status.Ok && audited >= 3, "the audit chain did not verify");

            // A crash report quoting the app's last line.
            ok &= Check(Program.RunApp(api, "crash-app-plain", out var crashed) && crashed == ChildProcess.KilledExitCode, "crash-app-plain did not crash");
            ok &= Check(Eventually(() => Has(log, "app.crash-app-plain", "crash of app.crash-app-plain: ")
                && Has(log, "app.crash-app-plain", "starting, and crashing on purpose")), "no crash report quoting crash-app-plain's last line");

            // That of a program of the system (#206).
            ok &= Check(Program.CrashesAndIsReported(process), "subsystem-tests did not crash");
            ok &= Check(Eventually(() => Has(log, "system.subsystem-tests", "crash of system.subsystem-tests: ")), "no crash report of subsystem-tests");

            // The kernel's own lines, and Input's keymap following its setting.
            ok &= Check(Eventually(() => Has(log, "kernel", "page tables: ")), "the kernel stream lacks the kernel's boot lines");
            ok &= Check(config.SetFor("system.input", "keymap", "uk") == Status.Ok
                && Eventually(() => Has(log, "kernel", "user input: keymap uk")), "Input did not follow its keymap setting");

            ok &= ReachesOnlyTheOwnersSettings();

            Debug.Print(ok ? "log-config: passed" : "log-config: failed");
            return ok;
        }

        // What the program Settings (#99) has, against Config's own check: the owner's settings, and neither others nor a section of its own.
        private static bool ReachesOnlyTheOwnersSettings()
        {
            var settings = new ConfigProxy(SystemLog.ConfigDelegator(LogBadges.OwnerSettings));
            var ok = Check(settings.GetFor(OwnerSettings.Input, OwnerSettings.Keymap, out var keymap) == Status.Ok && keymap == "uk", "Settings could not read the keymap");
            ok &= Check(settings.SetFor(OwnerSettings.Input, OwnerSettings.PointerSpeed, "150") == Status.Ok, "Settings could not set the speed");
            ok &= Check(settings.SetFor("system.storage", "write-back-seconds", "60") == Status.MissingRights, "Settings changed what is not the owner's");
            ok &= Check(settings.GetFor("app.log-app", "greeting", out var greeting) == Status.MissingRights && greeting.Length == 0, "Settings read an app's setting");
            ok &= Check(settings.Section("mine", "config.a = int 1", out _) == Status.MissingRights, "Settings got a section");
            return ok & Check(settings.Get(OwnerSettings.Keymap, out _) == Status.MissingRights, "Settings read as a section");
        }

        /// <summary>A setting over two boots (#78, the system scenario): the first changes it, the second finds it changed.</summary>
        public static bool IsSettingKept()
        {
            var section = SystemLog.Section("input", string.Empty);
            if (!Check(section.IsValid, "there is no section for Input"))
                return false;
            var input = new ConfigProxy(section);
            // What is on disk comes a moment after the volume.
            if (Eventually(() => input.Get("keymap", out var kept) == Status.Ok && kept == "uk", 5_000_000_000))
            {
                Debug.Print("log-config: the keymap is still the one of the boot before");
                return true;
            }

            var ok = Check(SystemLog.Config.SetFor("system.input", "keymap", "uk") == Status.Ok, "the keymap could not be set");
            Debug.Print("log-config: the keymap was set in the first boot");
            return ok;
        }

        // As many writers as an app started that often gets (#154), more than Log has names for.
        private static bool OneNameNeedsOneWriter(LogProxy delegator, LogProxy log)
        {
            const int starts = 1100;
            const string name = "app.often-started";
            for (var i = 1; i <= starts; i++)
            {
                if (delegator.Mint(name, 0, out var writer) != Status.Ok)
                    return false;
                var isWritten = i < starts || new LogProxy(writer).Write(LogLevel.Info, "the last start") == Status.Ok;
                writer.Close();
                if (!isWritten)
                    return false;
            }

            return Has(log, name, "the last start");
        }

        // The prompt, asked on a thread while Init types y and Enter; a session opened first must get none of it. Then a write
        // carrying the marker, which Console strips.
        private static bool Prompt(Endpoint inputEndpoint, Endpoint consoleEndpoint)
        {
            var asker = new ConsoleProxy(consoleEndpoint.ForSending(ServiceRoles.Prompt, out _));
            var reader = new ConsoleProxy(consoleEndpoint.ForSending(0, out _));
            var source = new InputProxy(inputEndpoint.ForSending(ServiceRoles.Source, out _));
            var ready = Notification.Create(out _);
            var ok = Check(reader.Open(ready.ForSignalling(out _), out var session) == Status.Ok, "no Console session");
            ok &= Check(reader.Prompt("refused?", out _) == Status.MissingRights, "a caller without the prompt role asked");

            ok &= Check(Answer(asker, source, "Enable the test setting?", KeyCode.Y, KeyCode.Enter), "the prompt did not take the typed yes");
            // The first Enter settles it (#149): what comes with it, as in a paste, cannot turn a no into a yes.
            ok &= Check(!Answer(asker, source, "Refuse the test setting?", KeyCode.N, KeyCode.Enter, KeyCode.Y), "a key after the answer changed it");
            ok &= Check(!Answer(asker, source, "Refuse it in a word?", KeyCode.Y, KeyCode.D, KeyCode.Enter, KeyCode.N, KeyCode.O, KeyCode.Enter), "a line that is no answer counted as one");
            ok &= Check(reader.Read(session, out _) == Status.WouldBlock, "a session saw the keys typed into the prompt");
            reader.Close(session);
            ok &= Check(reader.Write("log-config: marker \u001b[7mstripped\n") == Status.Ok, "Console refused a write");
            return ok;
        }

        // Asks on a thread while the keys are typed; whether the answer came and was yes.
        private static bool Answer(ConsoleProxy asker, InputProxy source, string question, params KeyCode[] keys)
        {
            var answered = false;
            var yes = false;
            Thread.Start(() =>
            {
                yes = asker.Prompt(question, out var answer) == Status.Ok && answer;
                answered = true;
            });
            Thread.Sleep(1500);             // what is typed at once does not count (#224)
            foreach (var key in keys)
            {
                source.Key(key, true);
                source.Key(key, false);
            }

            return Check(Eventually(() => answered), "the prompt was never answered") && yes;
        }

        private static bool Has(LogProxy log, string stream, string text)
        {
            for (ulong i = 0; log.Read(i, out var number, out var name, out _, out _, out var message) == Status.Ok; i = number + 1)
            {
                if (name == stream && message.IndexOf(text) >= 0)
                    return true;
            }

            return false;
        }

        private static bool Ended(Notification ended)
        {
            var deadline = Clock.MonotonicNanoseconds + WaitNanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                if (ended.Wait(1_000_000_000, out var bits) == Status.Ok && (bits & EndedBit) != 0)
                    return true;
            }

            return false;
        }

        private static bool Eventually(Func<bool> condition, ulong nanoseconds = WaitNanoseconds)
        {
            var deadline = Clock.MonotonicNanoseconds + nanoseconds;
            while (Clock.MonotonicNanoseconds < deadline)
            {
                if (condition())
                    return true;
                Thread.Sleep(50);
            }

            return false;
        }

        private static bool Check(bool condition, string failure)
        {
            if (!condition)
                Debug.Print("log-config: " + failure);
            return condition;
        }
    }
}
