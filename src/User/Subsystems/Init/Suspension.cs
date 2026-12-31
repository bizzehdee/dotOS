using System;
using DotOS.Abi;
using DotOS.Hardware;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Init
{
    /// <summary>
    /// Suspends the machine to memory and has everything go on after it (#109). What a step before the sleep did is undone when a later one is refused, in
    /// the same way as after a sleep.
    /// </summary>
    internal sealed class Suspension
    {
        private const byte SuspendedState = 3;
        private const uint MaxCpus = CpuRequestBits.MaxCpus;
        private const ulong RetryMilliseconds = 20;
        private const ulong LockNanoseconds = 10_000_000_000;
        private const ulong FlushNanoseconds = 60_000_000_000;
        private const ulong DriversNanoseconds = 120_000_000_000;
        private const ulong FirmwareNanoseconds = 10_000_000_000;

        private readonly Endpoint _display;
        private readonly Endpoint _files;
        private readonly Endpoint _device;
        private readonly Endpoint _acpi;
        private readonly HardwareRoot _root = new HardwareRoot(InitialHandles.Get(InitialHandles.FirstGrant + 1));

        /// <param name="display">Not valid while there is none: when it starts, it is locked.</param>
        /// <param name="acpi">Not valid on a machine without ACPI, which cannot be suspended.</param>
        public Suspension(Endpoint display, Endpoint files, Endpoint device, Endpoint acpi)
        {
            _display = display;
            _files = files;
            _device = device;
            _acpi = acpi;
        }

        /// <summary>What refused, when it is not the machine itself that cannot.</summary>
        public string RefusedBy { get; private set; } = string.Empty;

        /// <summary>Returns once the machine is awake again, or at once when something did not let it sleep.</summary>
        public Status Run()
        {
            byte typeA = 0, typeB = 0;
            var status = !_acpi.IsValid ? Status.NotImplemented : Firmware(acpi => acpi.SleepType(SuspendedState, out typeA, out typeB));
            if (status == Status.NotFound)
                status = Status.NotImplemented;
            if (status == Status.NotImplemented)
                return status;
            if (status != Status.Ok)
                return Refuse("the firmware", status);

            Debug.Print("suspending the machine");
            // Whoever wakes it is not always who had it sleep.
            var locked = _display.IsValid ? Status.TimedOut : Status.Ok;
            if (_display.IsValid)
                Bounded.Within(LockNanoseconds, () => locked = Bounded.Call(_display, ServiceRoles.Admin, own => new DisplayProxy(own).Secure()));
            if (locked != Status.Ok)
                return Refuse("the display, which did not lock the screen", locked);
            // Whatever happens to it while it sleeps, no file is lost.
            var flushed = Status.TimedOut;
            var until = Clock.MonotonicNanoseconds + FlushNanoseconds;
            Bounded.Within(FlushNanoseconds, () => flushed = Flush(until));
            if (flushed != Status.Ok)
                return Refuse("a volume that could not be written", flushed);
            status = SuspendDrivers();
            if (status != Status.Ok)
                return status;

            status = Firmware(acpi => acpi.PrepareForSleep(SuspendedState));
            if (status != Status.Ok)
                Refuse("the firmware", status);
            var stopped = new bool[MaxCpus];
            if (status == Status.Ok)
                status = StopCpus(stopped);
            if (status == Status.Ok)
            {
                status = _root.SuspendMachine(typeA, typeB);
                if (status is not (Status.Ok or Status.NotImplemented))
                    Refuse("the machine, which did not fall asleep", status);
            }

            StartCpus(stopped);
            var woke = Firmware(acpi => acpi.Woke(SuspendedState));
            if (woke != Status.Ok)
                Debug.Print("the firmware had a problem after the sleep: " + ((ulong)woke).ToString());
            ResumeDrivers();
            Debug.Print(status == Status.Ok ? "the machine is awake again" : "the machine was not suspended");
            return status;
        }

        // A volume that has as many calls as it takes says to come again.
        private Status Flush(ulong until)
        {
            while (true)
            {
                var status = Bounded.Call(_files, ServiceRoles.Admin, own => new FileSystemProxy(own).Flush());
                if (status != Status.WouldBlock || Clock.MonotonicNanoseconds > until)
                    return status;
                Thread.Sleep(RetryMilliseconds);
            }
        }

        private Status Refuse(string by, Status status)
        {
            // To whoever asked, that one would mean that there is no answer yet.
            if (status == Status.WouldBlock)
                status = Status.TimedOut;
            RefusedBy = by;
            Debug.Print("the machine is not suspended because of " + by + ": " + ((ulong)status).ToString());
            return status;
        }

        private Status SuspendDrivers()
        {
            var bits = Await((device, done) => device.SuspendDrivers(done), out var status);
            if (status != Status.Ok)
                return Refuse("the device manager", status);
            if ((bits & IDeviceManager.EjectedBit) != 0)
                return Status.Ok;
            if (bits == 0)
            {
                // It may still get there, and then it must not wait for a sleep that does not come.
                ResumeDrivers();
                return Refuse("the drivers, which took too long", Status.TimedOut);
            }

            var driver = string.Empty;
            status = Bounded.Call(_device, IDeviceManager.InitBadge, own => new DeviceManagerProxy(own).SuspendAnswer(out driver));
            return Refuse("the driver " + driver, status == Status.Ok ? Status.DeviceError : status);
        }

        private void ResumeDrivers()
        {
            var bits = Await((device, done) => device.ResumeDrivers(done), out var status);
            if (bits == 0)
                Debug.Print("not every driver goes on: " + ((ulong)(status == Status.Ok ? Status.TimedOut : status)).ToString());
        }

        // What `call` had signalled, 0 when nothing was in time.
        private ulong Await(Func<DeviceManagerProxy, Notification, Status> call, out Status status)
        {
            var done = Notification.Create(out status);
            if (status != Status.Ok)
                return 0;
            var signaller = done.ForSignalling(out status);
            if (status == Status.Ok)
                status = Bounded.Call(_device, IDeviceManager.InitBadge, own => call(new DeviceManagerProxy(own), signaller));
            if (signaller.IsValid)
                signaller.Close();
            ulong bits = 0;
            if (status == Status.Ok && done.Wait(DriversNanoseconds, out bits) != Status.Ok)
                bits = 0;
            done.Close();
            return bits;
        }

        private Status StopCpus(bool[] stopped)
        {
            for (uint cpu = 0; cpu < MaxCpus && _root.LookAtCpu(cpu, out var isOnline) == Status.Ok; cpu++)
            {
                if (!isOnline)
                    continue;
                var status = _root.ChangeCpu(cpu, false, out _);
                // The one that booted stays on, and sleeps with the machine.
                if (status == Status.NotImplemented)
                    continue;
                if (status != Status.Ok)
                    return Refuse("cpu " + cpu.ToString(), status);
                stopped[cpu] = true;
            }

            return Status.Ok;
        }

        private void StartCpus(bool[] stopped)
        {
            for (uint cpu = 0; cpu < MaxCpus; cpu++)
            {
                var status = stopped[cpu] ? _root.ChangeCpu(cpu, true, out _) : Status.Ok;
                if (status != Status.Ok)
                    Debug.Print("cpu " + cpu.ToString() + " did not come back: " + ((ulong)status).ToString());
            }
        }

        private Status Firmware(Func<AcpiProxy, Status> call)
        {
            var status = Status.TimedOut;
            Bounded.Within(FirmwareNanoseconds, () => status = Bounded.Call(_acpi, IAcpi.InitBadge, own => call(new AcpiProxy(own))));
            return status;
        }
    }
}
