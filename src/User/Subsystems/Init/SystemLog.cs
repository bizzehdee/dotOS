using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Init
{
    /// <summary>
    /// Init's side of Log and Config (#60): its own capabilities (system delegator, reporter and reader), the writers and
    /// sections it mints for subsystems under <c>system.</c>, and the delegators it hands ApiNative and Device. Set up once
    /// both have started; every method does nothing before then.
    /// </summary>
    internal static class SystemLog
    {
        private static Endpoint s_logEndpoint;
        private static Endpoint s_configEndpoint;

        /// <summary>Init's Log capability: it mints, asks for crash reports and reads.</summary>
        public static LogProxy Log { get; private set; }

        /// <summary>Init's Config capability: it mints sections and sets any setting.</summary>
        public static ConfigProxy Config { get; private set; }

        public static void Use(Endpoint logEndpoint, Endpoint configEndpoint)
        {
            s_logEndpoint = logEndpoint;
            s_configEndpoint = configEndpoint;
            Log = new LogProxy(logEndpoint.ForSending(LogBadges.SystemDelegator | LogBadges.Reporter | LogBadges.Reader, out _));
            Config = new ConfigProxy(configEndpoint.ForSending(LogBadges.SystemDelegator, out _));
        }

        /// <summary>A writer for <c>system.&lt;name&gt;</c> with <paramref name="flags"/>; an empty endpoint when it cannot be made.</summary>
        public static Endpoint Writer(string name, ulong flags)
        {
            if (Log == null)
                return default;
            var status = Log.Mint("system." + name, flags, out var writer);
            if (status != Status.Ok)
                Debug.Print("no Log writer for " + name + ": " + ((ulong)status).ToString());
            return writer;
        }

        /// <summary>The section <c>system.&lt;name&gt;</c> with the settings <paramref name="schema"/> declares.</summary>
        public static Endpoint Section(string name, string schema)
        {
            if (Config == null)
                return default;
            var status = Config.Section("system." + name, schema, out var section);
            if (status != Status.Ok)
                Debug.Print("no Config section for " + name + ": " + ((ulong)status).ToString());
            return section;
        }

        /// <summary>A Config capability that mints under <paramref name="delegator"/>'s prefix (ApiNative's, Device's).</summary>
        public static Endpoint ConfigDelegator(ulong delegator) =>
            Config == null ? default : s_configEndpoint.ForSharing(delegator, out _);

        /// <summary>Has Log and Config write what they hold and then no more (#78), and waits for that, but not for ever: the disk may be gone.</summary>
        public static void Finish()
        {
            const ulong patience = 10_000_000_000;
            foreach (var name in new[] { "Config", "Log" })
            {
                var done = Notification.Create(out var status);
                if (status != Status.Ok)
                    return;
                var told = done.ForSignalling(out _);
                status = name == "Log" ? Log?.Finish(told) ?? Status.Ok : Config?.Finish(told) ?? Status.Ok;
                if (status == Status.Ok && Log != null)
                    status = done.Wait(patience, out _);
                if (status != Status.Ok)
                    Debug.Print(name + " could not write everything: " + ((ulong)status).ToString());
                done.Close();
            }
        }

        /// <summary>
        /// A crash report for <c>system.&lt;name&gt;</c>, with the fault, sent from a thread of its own: Init keeps Log's endpoint,
        /// so a call to a Log that is down waits for it, and supervision must never wait on Log.
        /// </summary>
        public static void CrashReport(string name, string fault)
        {
            var log = Log;
            if (log != null)
                Thread.Start(() => log.CrashReport("system." + name, fault));
        }
    }
}
