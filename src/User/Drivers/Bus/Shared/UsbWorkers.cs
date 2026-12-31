#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Usb
{
    /// <summary>The devices of a USB class driver (#82), each with its <see cref="UsbLink"/> and a thread. A device may take its time, which Device does not wait for.</summary>
    internal sealed class UsbWorkers
    {
        private const ulong NanosecondsPerMillisecond = 1_000_000;
        private const ulong RestMilliseconds = 8_000;           // less than Device waits for a driver
        private const int LookMilliseconds = 2;

        private readonly List<Worker> _workers = new List<Worker>();

        /// <param name="work">Makes what the thread does, until the link is over.</param>
        public Status Add(DeviceContext device, Func<UsbLink, Action<string>, Action> work)
        {
            var status = device.UsbInterface(out var usb);
            UsbLink? link = null;
            if (status == Status.Ok)
                status = UsbLink.Open(usb, () => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond, out link);
            if (status != Status.Ok)
                return status;
            var id = device.Id;
            var run = work(link!, line => Debug.Print("device " + id + ": " + line));
            var thread = Thread.Start(() =>
            {
                run();
                link!.Leave();
            });
            if (thread == null)
            {
                link!.Close();
                return Status.QuotaExceeded;
            }

            _workers.Add(new Worker(id, link!, thread));
            return Status.Ok;
        }

        public Status Remove(DeviceContext device)
        {
            var index = _workers.FindIndex(each => each.Id == device.Id);
            if (index < 0)
                return Status.InvalidArgument;
            var worker = _workers[index];
            _workers.RemoveAt(index);
            worker.Stop();
            return Status.Ok;
        }

        /// <summary>Before the machine sleeps (#109): once each thread is done with what it is in the middle of.</summary>
        public Status Suspend()
        {
            foreach (var worker in _workers)
                worker.Link.Suspend();
            var end = Clock.MonotonicNanoseconds + RestMilliseconds * NanosecondsPerMillisecond;
            while (_workers.Exists(each => !each.Link.IsResting))
            {
                if (Clock.MonotonicNanoseconds >= end)
                {
                    Resume();
                    return Status.TimedOut;
                }

                Thread.Sleep(LookMilliseconds);
            }

            return Status.Ok;
        }

        public Status Resume()
        {
            foreach (var worker in _workers)
                worker.Link.Resume();
            return Status.Ok;
        }

        public Status Stop()
        {
            foreach (var worker in _workers)
                worker.Stop();
            _workers.Clear();
            return Status.Ok;
        }

        private sealed class Worker
        {
            private readonly Thread _thread;

            public Worker(ulong id, UsbLink link, Thread thread)
            {
                Id = id;
                Link = link;
                _thread = thread;
            }

            public ulong Id { get; }

            public UsbLink Link { get; }

            public void Stop()
            {
                Link.Cancel();
                _thread.Join();
                Link.Close();
            }
        }
    }
}
