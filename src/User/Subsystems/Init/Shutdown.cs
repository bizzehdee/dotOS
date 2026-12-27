using System;
using DotKernel.Abi;
using DotKernel.AcpiSubsystem;
using DotKernel.AcpiSubsystem.Sleep;
using DotKernel.Hardware;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Init
{
    /// <summary>
    /// What a shutdown (#79) needs besides stopping each subsystem: from <see cref="Begin"/> on nothing is restarted, and the machine stops however long
    /// the rest takes.
    /// </summary>
    internal static class Shutdown
    {
        private const ulong LongestMilliseconds = 180_000;
        private const ulong AppsNanoseconds = 15_000_000_000;
        private const ulong FirmwareNanoseconds = 10_000_000_000;
        private const ulong DoneBit = 1;
        private const byte PowerOffState = 5;

        private static volatile bool s_isUnderWay;
        private static volatile bool s_isRestart;
        private static volatile bool s_hasSleepType;
        private static byte s_sleepTypeA;
        private static byte s_sleepTypeB;

        public static bool IsUnderWay => s_isUnderWay;

        public static void Begin(bool isRestart)
        {
            s_isRestart = isRestart;
            s_isUnderWay = true;
            Debug.Print(isRestart ? "stopping everything, then restarting the machine" : "stopping everything, then turning the machine off");
            Thread.Start(() =>
            {
                Thread.Sleep(LongestMilliseconds);
                Debug.Print("stopping took too long; what is left ends now");
                StopMachine();
            });
        }

        /// <summary>Every app ends; the call returns even if ApiNative does not answer.</summary>
        public static void CloseApps(Endpoint apiEndpoint)
        {
            var status = Status.PeerDied;
            if (!Within(AppsNanoseconds, () => status = Call(apiEndpoint, INativeApi.InitBadge, own => new NativeApiProxy(own).CloseApps())) || status != Status.Ok)
                Debug.Print("not every app could be closed: " + ((ulong)status).ToString());
        }

        /// <summary>
        /// The firmware's part (#68), while the ACPI subsystem still runs: what turns the machine off, and the methods that come before that. Without
        /// the subsystem its tables are searched for the first, and the second is left out.
        /// </summary>
        public static void PrepareFirmware(Endpoint acpiEndpoint)
        {
            if (!s_isUnderWay || s_isRestart)
                return;
            var isDone = Within(FirmwareNanoseconds, () => Call(acpiEndpoint, IAcpi.InitBadge, own =>
            {
                var acpi = new AcpiProxy(own);
                var status = acpi.SleepType(PowerOffState, out var a, out var b);
                if (status == Status.Ok)
                {
                    Take(a, b);
                    status = acpi.PrepareForSleep(PowerOffState);
                }

                // On arm64 there may be no such state; the machine is turned off another way.
                if (status is not (Status.Ok or Status.NotFound))
                    Debug.Print("the firmware could not prepare for turning off: " + ((ulong)status).ToString());
                return status;
            }));
            if (!isDone)
                Debug.Print("the firmware did not prepare for turning off in time");
            if (!s_hasSleepType)
                Search();
        }

        /// <summary>The kernel's last step. It returns only without the right to it.</summary>
        public static void StopMachine()
        {
            var root = new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var status = s_isRestart ? root.RestartMachine() : s_hasSleepType ? root.TurnMachineOff(s_sleepTypeA, s_sleepTypeB) : root.TurnMachineOff();
            Debug.Print("the kernel did not stop the machine: " + ((ulong)status).ToString());
        }

        private static void Search()
        {
            if (new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1)).CopyFirmware(false, out var tables) != Status.Ok)
                return;
            var copy = tables.ReadAll(out _);
            tables.Close();
            var reader = copy == null ? null : AcpiTableReader.Open(copy);
            for (var i = 0; reader != null && i < reader.Count; i++)
            {
                if (!reader.TryGet(i, out var offset, out var length))
                    continue;
                var table = new byte[length];
                Array.Copy(copy, offset, table, 0, length);
                if (!PowerOffSearch.TryFind(table, out var type))
                    continue;
                Take(type.A, type.B);
                return;
            }
        }

        private static void Take(byte a, byte b)
        {
            s_sleepTypeA = a;
            s_sleepTypeB = b;
            s_hasSleepType = true;
        }

        private static Status Call(Endpoint endpoint, ulong badge, Func<Endpoint, Status> call)
        {
            var own = endpoint.ForSending(badge, out var status);
            if (status != Status.Ok)
                return status;
            status = call(own);
            own.Close();
            return status;
        }

        // On a thread of its own, which stays behind when what it called does not answer.
        private static bool Within(ulong nanoseconds, Action action)
        {
            var done = Notification.Create(out var status);
            if (status != Status.Ok || Thread.Start(() =>
            {
                action();
                done.Signal(DoneBit);
            }) == null)
                return false;
            return done.Wait(nanoseconds, out _) == Status.Ok;
        }
    }
}
