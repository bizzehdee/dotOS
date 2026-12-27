using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.ShellSubsystem
{
    /// <summary>Starts apps through ApiNative (#78). The shell takes the next command meanwhile; a thread for each app says how it ended.</summary>
    internal static class AppRunner
    {
        private const ulong EndedBit = 1;

        public static Status Start(INativeApi api, string name, string arguments, Action<string> writeLine)
        {
            var ended = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var theirs = ended.ForSignalling(out status);
            ulong app = 0;
            if (status == Status.Ok)
            {
                status = api.StartApp(name, arguments, theirs, out app);
                theirs.Close();
            }

            if (status != Status.Ok)
            {
                ended.Close();
                return status;
            }

            Thread.Start(() => Watch(api, name, app, ended, writeLine));
            return Status.Ok;
        }

        private static void Watch(INativeApi api, string name, ulong app, Notification ended, Action<string> writeLine)
        {
            ulong bits;
            Status status;
            do
            {
                status = ended.Wait(out bits);
            }
            while (status == Status.Ok && (bits & EndedBit) == 0);
            ended.Close();
            ulong code = 0;
            if (status == Status.Ok)
                status = api.AppExitStatus(app, out code);
            writeLine(name + (status != Status.Ok ? " ended, and nobody knows how"
                : code == ChildProcess.KilledExitCode ? " was ended by a fault or by the system"
                : " ended with status " + code.ToString()));
        }
    }
}
