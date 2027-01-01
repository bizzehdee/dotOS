using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.ClosingApp
{
    /// <summary>
    /// An app that is there when the machine stops (#79). It writes to <c>work.txt</c> all the time. Called <c>polite</c>, it asks to be told, and
    /// then ends its file with the word <c>finished</c>; <c>deaf</c>, it is told and goes on; <c>plain</c>, it never asks. No app may end the
    /// others. Called <c>count</c>, it only says how many CPUs there are (#229).
    /// </summary>
    public static class Program
    {
        private const ulong WorkNanoseconds = 50_000_000;
        private const ulong RetryMilliseconds = 100;

        public static int Main(string[] args)
        {
            var kind = args.Length == 1 ? args[0] : "plain";
            if (kind == "count")
            {
                Debug.Print("counts " + Environment.ProcessorCount.ToString());
                return 0;
            }

            if (kind == "polite" && new NativeApiProxy(new Endpoint(InitialHandles.Get(NativeApi.ApiHandle))).CloseApps() != Status.MissingRights)
            {
                Debug.Print("an app may end every app");
                return 1;
            }

            var closing = default(Notification);
            var status = Status.Ok;
            if (kind == "plain")
                closing = Notification.Create(out status);
            else
                status = NativeApi.Closing(out closing);
            if (status != Status.Ok)
                return 1;
            var file = Open(kind + ".txt");
            // Before it says so: the machine may be told to stop at once (#175).
            if (file.Append(Text("working\n")) != Status.Ok)
                return 1;
            Debug.Print(kind + " began with " + Environment.ProcessorCount.ToString());
            Debug.Print(kind + " works");
            while (closing.Wait(WorkNanoseconds, out _) != Status.Ok || kind == "deaf")
                file.Append(Text("working\n"));
            Debug.Print(kind + " still has " + Environment.ProcessorCount.ToString());
            status = file.Append(Text("finished\n"));
            Debug.Print(status == Status.Ok ? kind + " finished" : "could not finish: " + ((ulong)status).ToString());
            return status == Status.Ok ? 0 : 1;
        }

        // The system volume may still be on its way.
        private static OpenedFile Open(string name)
        {
            while (true)
            {
                if (NativeApi.Data(out var own) == Status.Ok && own.OpenFile(name, FileRights.Read | FileRights.Write, FileCreation.Always, out var file) == Status.Ok)
                    return file;
                Thread.Sleep(RetryMilliseconds);
            }
        }

        private static byte[] Text(string text)
        {
            var bytes = new byte[text.Length];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)text[i];
            return bytes;
        }
    }
}
