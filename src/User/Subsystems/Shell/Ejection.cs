using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.ShellSubsystem
{
    /// <summary>An ejection that Device is asked for (#72), and its end.</summary>
    internal static class Ejection
    {
        // Storage has 30 s to write its disks out, and then each driver behind the slot 10 s.
        private const ulong WaitNanoseconds = 90_000_000_000;

        /// <summary><see cref="Status.Ok"/> once the device can be taken out; <see cref="Status.WouldBlock"/> when it stays in use.</summary>
        public static Status Run(IDeviceManager device, string name)
        {
            var done = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var theirs = done.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = device.Eject(name, theirs);
                theirs.Close();
            }

            if (status == Status.Ok)
            {
                status = done.Wait(WaitNanoseconds, out var answer);
                if (status == Status.Ok && (answer & IDeviceManager.EjectedBit) == 0)
                    status = Status.WouldBlock;
            }

            done.Close();
            return status;
        }
    }
}
