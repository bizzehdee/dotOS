#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Subsystems;
using DotKernel.User.Runtime;

namespace DotKernel.DeviceSubsystem
{
    /// <summary>Takes a driver's file of <paramref name="length"/> bytes; null when it is taken, otherwise why not.</summary>
    internal delegate string? DriverTaker(string name, OpenedFile file, int length);

    /// <summary>
    /// The drivers in <c>/System/Drivers</c> as Package's DriverStore writes them (#80): of each, the file with the highest number that is taken.
    /// For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal sealed class DriverDisk
    {
        private const string FileEnd = ".tar";

        private readonly OpenedDirectory _drivers;
        private readonly string _architecture;

        /// <param name="drivers">The capability to <c>/System/Drivers</c>.</param>
        public DriverDisk(OpenedDirectory drivers, string architecture)
        {
            _drivers = drivers;
            _architecture = architecture;
        }

        /// <summary>
        /// Offers every driver to <paramref name="take"/>. One that cannot be read is skipped. Not Ok when the volume is not there, or went: then it
        /// is to be done again.
        /// </summary>
        public Status ReadAll(DriverTaker take)
        {
            var status = NumberedNames.In(_drivers, string.Empty, out var names);
            foreach (var name in names)
            {
                if (status != Status.Ok)
                    return status;
                // Nothing else is Package's.
                if (FileNames.IsSafe(name) && IsGone(Read(name, take)))
                    status = Status.PeerDied;
            }

            return status;
        }

        /// <summary><see cref="Status.NotFound"/> when there is none for this architecture that is taken.</summary>
        public Status Read(string name, DriverTaker take)
        {
            var directory = name + "/" + _architecture;
            var status = NumberedNames.In(_drivers, directory, out var files);
            if (status is Status.NotFound or Status.WrongType)
                return Status.NotFound;
            if (status != Status.Ok)
                return status;
            for (var below = int.MaxValue; ;)
            {
                var number = 0;
                foreach (var file in files)
                {
                    var at = NumberedNames.Read(file, FileEnd);
                    number = at < below && at > number ? at : number;
                }

                if (number == 0)
                    return Status.NotFound;
                var path = directory + "/" + NumberedNames.Of(number) + FileEnd;
                status = Offer(name, path, take, out var refusal);
                if (status == Status.Ok)
                    return status;
                if (IsGone(status))
                    return status;
                Debug.Print("refused " + path + ": " + refusal);
                below = number;
            }
        }

        private Status Offer(string name, string path, DriverTaker take, out string refusal)
        {
            refusal = "it cannot be read";
            var status = _drivers.OpenFile(path, FileRights.Read, FileCreation.Never, out var file);
            if (status != Status.Ok)
                return status;
            status = file.Length(out var length);
            if (status == Status.Ok)
            {
                var why = length is 0 or > IDeviceManager.MaxDriverBytes ? "it is empty or too large" : take(name, file, (int)length);
                refusal = why ?? string.Empty;
                status = why == null ? Status.Ok : Status.InvalidArgument;
            }

            file.Close();
            return status;
        }

        private static bool IsGone(Status status) => status is Status.PeerDied or Status.DeviceRemoved or Status.InvalidHandle;
    }
}
