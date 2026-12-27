#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// The disks that are to leave (#72), for which FileSystem has to let go of their volumes first. Each time a disk is to leave has a number
    /// of its own, so an answer that comes too late counts for nothing.
    /// </summary>
    internal sealed class LeavingDisks
    {
        private readonly List<Asking> _askings = new List<Asking>();
        private Lock _lock = new Lock();

        /// <summary>Listed from now on, until <see cref="End"/>.</summary>
        /// <param name="number">Greater than any before.</param>
        /// <param name="firstVolume">The number of the disk's first volume; the others follow.</param>
        /// <param name="volumes">How many it has.</param>
        public Status Begin(ulong number, ulong firstVolume, uint volumes)
        {
            var answered = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            _lock.Enter();
            _askings.Add(new Asking(number, firstVolume, volumes, answered));
            _lock.Exit();
            return Status.Ok;
        }

        /// <summary>The first after number <paramref name="after"/>, answered or not; false past the last.</summary>
        public bool Next(ulong after, out ulong number, out ulong firstVolume, out uint volumes)
        {
            number = firstVolume = 0;
            volumes = 0;
            _lock.Enter();
            foreach (var asking in _askings)
            {
                if (asking.Number <= after || (number != 0 && asking.Number > number))
                    continue;
                number = asking.Number;
                firstVolume = asking.FirstVolume;
                volumes = asking.Volumes;
            }

            _lock.Exit();
            return number != 0;
        }

        /// <summary>The first answer counts; <see cref="Status.NotFound"/> for any other.</summary>
        public Status Answer(ulong number, Status answer)
        {
            _lock.Enter();
            var asking = _askings.Find(each => each.Number == number && !each.IsAnswered);
            if (asking != null)
            {
                asking.IsAnswered = true;
                asking.Result = answer;
                asking.Answered.Signal(1);
            }

            _lock.Exit();
            return asking == null ? Status.NotFound : Status.Ok;
        }

        /// <summary>The disk went by itself: nobody has to be waited for.</summary>
        public void Abandon(ulong firstVolume)
        {
            _lock.Enter();
            var asking = _askings.Find(each => each.FirstVolume == firstVolume);
            _lock.Exit();
            if (asking != null)
                Answer(asking.Number, Status.DeviceRemoved);
        }

        /// <summary>The answer; <see cref="Status.TimedOut"/> without one, and then none counts any more.</summary>
        public Status Wait(ulong number, ulong nanoseconds)
        {
            _lock.Enter();
            var asking = _askings.Find(each => each.Number == number);
            _lock.Exit();
            if (asking == null)
                return Status.NotFound;
            asking.Answered.Wait(nanoseconds, out _);
            _lock.Enter();
            if (!asking.IsAnswered)
            {
                asking.IsAnswered = true;
                asking.Result = Status.TimedOut;
            }

            _lock.Exit();
            return asking.Result;
        }

        /// <summary>The disk has left, or stays: it is listed no more.</summary>
        public void End(ulong number)
        {
            _lock.Enter();
            var index = _askings.FindIndex(each => each.Number == number);
            if (index >= 0)
            {
                _askings[index].Answered.Close();
                _askings.RemoveAt(index);
            }

            _lock.Exit();
        }

        private sealed class Asking
        {
            public Asking(ulong number, ulong firstVolume, uint volumes, Notification answered)
            {
                Number = number;
                FirstVolume = firstVolume;
                Volumes = volumes;
                Answered = answered;
            }

            public ulong Number { get; }

            public ulong FirstVolume { get; }

            public uint Volumes { get; }

            public Notification Answered { get; }

            public bool IsAnswered { get; set; }

            public Status Result { get; set; }
        }
    }
}
