using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DeviceSubsystem
{
    /// <summary>
    /// Suspending every driver before the machine sleeps, and having them go on after it (#109). The worker does both and nothing in between, so that no
    /// device is handed over or removed meanwhile.
    /// </summary>
    internal sealed partial class DeviceService
    {
        private readonly Notification _awake = Notification.Create(out _);
        private bool _isSuspending;             // under the lock, until the drivers go on
        private Notification _resumed;
        private Status _suspendResult;
        private string _refusedBy = string.Empty;

        public Status SuspendDrivers(Notification done)
        {
            var status = IpcServer.CallerBadge != IDeviceManager.InitBadge ? Status.MissingRights : Status.Ok;
            s_lock.Enter();
            if (status == Status.Ok)
                status = _isSuspending ? Status.AlreadyExists : Queue(new Work(WorkKind.Sleep, null, null, null) { Done = done });
            _isSuspending |= status == Status.Ok;
            s_lock.Exit();
            if (status != Status.Ok)
                done.Close();
            return status;
        }

        public Status SuspendAnswer(out string refusedBy)
        {
            refusedBy = string.Empty;
            if (IpcServer.CallerBadge != IDeviceManager.InitBadge)
                return Status.MissingRights;
            s_lock.Enter();
            refusedBy = _refusedBy;
            var status = _suspendResult;
            s_lock.Exit();
            return status;
        }

        public Status ResumeDrivers(Notification done)
        {
            var status = IpcServer.CallerBadge != IDeviceManager.InitBadge ? Status.MissingRights : Status.Ok;
            s_lock.Enter();
            if (status == Status.Ok && (!_isSuspending || _resumed.IsValid))
                status = Status.NotFound;
            if (status == Status.Ok)
                _resumed = done;
            s_lock.Exit();
            if (status == Status.Ok)
                _awake.Signal(DoneBit);
            else
                done.Close();
            return status;
        }

        private void Sleep(Work work)
        {
            var instances = ChildrenFirst();
            var status = Status.Ok;
            var suspended = 0;
            while (suspended < instances.Length && status == Status.Ok)
            {
                var instance = instances[suspended];
                // One that ended is started again afterwards.
                status = instance.HasEnded ? Status.Ok : Guarded(instance, "Suspend", () => instance.Control.Suspend());
                // It cannot, so it is started anew once the machine is awake.
                if (status == Status.NotImplemented)
                    status = Status.Ok;
                if (status == Status.Ok)
                    suspended++;
            }

            s_lock.Enter();
            _suspendResult = status;
            _refusedBy = status == Status.Ok ? string.Empty : instances[suspended].Driver.Name;
            if (status != Status.Ok)
                _isSuspending = false;
            s_lock.Exit();
            if (status == Status.Ok)
            {
                Debug.Print("" + suspended + " drivers are suspended");
                Finish(work, isDone: true);
                _awake.Wait(out _);
            }
            else
            {
                Debug.Print("" + instances[suspended].Driver.Name + " cannot be suspended: " + ((ulong)status).ToString());
            }

            for (var i = suspended - 1; i >= 0; i--)
                GoOn(instances, i);
            if (status != Status.Ok)
            {
                Finish(work, isDone: false);
                return;
            }

            Debug.Print("the drivers go on");
            s_lock.Enter();
            var resumed = _resumed;
            _resumed = default;
            _isSuspending = false;
            s_lock.Exit();
            resumed.Signal(IDeviceManager.EjectedBit);
            resumed.Close();
        }

        private void GoOn(Instance[] instances, int at)
        {
            var instance = instances[at];
            if (instance == null || instance.HasEnded)
                return;                 // the worker starts it again next
            var status = Guarded(instance, "Resume", () => instance.Control.Resume());
            if (status == Status.Ok || instance.HasEnded)
                return;
            Debug.Print("" + instance.Driver.Name + " cannot go on after a sleep; starting it again");
            // What is below it goes with it. Those drivers still wait for theirs, so they could not let go of their devices in order.
            var count = 1;
            var ending = new Instance[at + 1];
            ending[0] = instance;
            for (var i = at - 1; i >= 0; i--)
            {
                if (instances[i] == null || !IsBelow(instances[i], instance))
                    continue;
                ending[count++] = instances[i];
                instances[i] = null;
            }

            var nodes = new Node[count][];
            for (var i = 0; i < count; i++)
            {
                nodes[i] = NodesOf(ending[i]);
                End(ending[i]);
            }

            for (var i = 0; i < count; i++)
            {
                foreach (var node in nodes[i])
                {
                    if (!node.Removed)
                        TakeBack(node);
                }
            }

            for (var i = 0; i < count; i++)
            {
                // It did not crash: no start is counted against it.
                var next = EnsureRunning(Current(ending[i].Driver));
                if (next == null)
                    continue;
                next.Restarts = ending[i].Restarts;
                foreach (var node in nodes[i])
                {
                    if (!node.Removed)
                        Bind(node);
                }
            }
        }

        private Instance[] ChildrenFirst()
        {
            s_lock.Enter();
            var count = 0;
            foreach (var instance in _instances)
                count += instance == null || instance.Stopping ? 0 : 1;
            var running = new Instance[count];
            count = 0;
            foreach (var instance in _instances)
            {
                if (instance != null && !instance.Stopping)
                    running[count++] = instance;
            }

            s_lock.Exit();
            var order = SleepOrder.ChildrenFirst(count, (one, other) => IsBelow(running[one], running[other]));
            var ordered = new Instance[count];
            for (var i = 0; i < count; i++)
                ordered[i] = running[order[i]];
            return ordered;
        }

        private bool IsBelow(Instance one, Instance other)
        {
            s_lock.Enter();
            var isBelow = false;
            for (var i = 0; i < MaxNodes && !isBelow; i++)
            {
                if (_nodes[i] == null || _nodes[i].Instance != one)
                    continue;
                for (var above = Find(_nodes[i].Parent); above != null && !isBelow; above = Find(above.Parent))
                    isBelow = above.Instance == other;
            }

            s_lock.Exit();
            return isBelow;
        }
    }
}
