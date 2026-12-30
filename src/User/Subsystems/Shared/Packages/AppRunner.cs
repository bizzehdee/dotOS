using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Processes;
using DotOS.User.Runtime;

namespace DotOS.Subsystems
{
    /// <summary>Starts apps through ApiNative (#78), for the shell and for Software (#98). With <see cref="Start"/> the caller goes on, and a thread for each app says how it ended.</summary>
    internal static class AppRunner
    {
        private const ulong EndedBit = 1;

        /// <summary>Runs it, and waits until it has ended. True when it ended with status 0; the app says itself why not.</summary>
        public static bool Run(INativeApi api, string name, string arguments, Action<string> writeLine)
        {
            var status = Begin(api, name, arguments, out var app, out var ended);
            if (status != Status.Ok)
            {
                writeLine(status == Status.QuotaExceeded ? Room.NoneFor(name) : name + " could not be started: status " + ((ulong)status).ToString());
                return false;
            }

            status = End(api, app, ended, out var code);
            if (status != Status.Ok || code == ChildProcess.KilledExitCode)
                writeLine(name + " was ended by a fault or by the system");
            return status == Status.Ok && code == 0;
        }

        public static Status Start(INativeApi api, string name, string arguments, Action<string> writeLine)
        {
            var status = Begin(api, name, arguments, out var app, out var ended);
            if (status == Status.Ok)
                Thread.Start(() => Watch(api, name, app, ended, writeLine));
            return status;
        }

        private static Status Begin(INativeApi api, string name, string arguments, out ulong app, out Notification ended)
        {
            app = 0;
            ended = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var theirs = ended.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = api.StartApp(name, arguments, theirs, out app);
                theirs.Close();
            }

            if (status != Status.Ok)
                ended.Close();
            return status;
        }

        private static void Watch(INativeApi api, string name, ulong app, Notification ended, Action<string> writeLine)
        {
            var status = End(api, app, ended, out var code);
            writeLine(name + (status != Status.Ok ? " ended, and nobody knows how"
                : code == ChildProcess.KilledExitCode ? " was ended by a fault or by the system"
                : " ended with status " + code.ToString()));
        }

        private static Status End(INativeApi api, ulong app, Notification ended, out ulong code)
        {
            ulong bits;
            Status status;
            do
            {
                status = ended.Wait(out bits);
            }
            while (status == Status.Ok && (bits & EndedBit) == 0);
            ended.Close();
            code = 0;
            return status == Status.Ok ? api.AppExitStatus(app, out code) : status;
        }
    }
}
