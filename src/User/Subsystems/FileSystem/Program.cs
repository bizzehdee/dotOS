#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.FileSystemSubsystem
{
    /// <summary>
    /// The FileSystem subsystem (#75): serves <see cref="IFileSystem"/> on the endpoint Init gave it until Init closes it. Its other grants
    /// are Storage and Device, each with the one role for it, and Time. Its argument is the system volume's id (#77), or nothing.
    /// </summary>
    internal static class Program
    {
        // However many volumes keep their share busy, these are left for the rest.
        private const int SpareThreads = 4;
        private const ulong StackBytes = 128 * 1024;

        private static Lock s_lock;
        private static int s_threads;

        private static int Main(string[] args)
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var storage = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var devices = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var clock = new FileClock(new TimeProxy(new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3))));
            var mounts = new MountTable();
            var requests = new FileRequests(mounts, new SessionTable(() => Clock.MonotonicNanoseconds), endpoint.ForSending, endpoint.ForSharing, clock.Now);
            var dispatcher = new FileSystemDispatcher(requests);
            var follower = !endpoint.IsValid || !storage.IsValid || !devices.IsValid || !EnsureThreads(endpoint, dispatcher, 0) ? null
                : VolumeFollower.Start(storage, devices, mounts, args.Length == 0 ? string.Empty : args[0], clock.Now, () => EnsureThreads(endpoint, dispatcher, mounts.All().Length));
            if (follower == null)
            {
                Debug.Print("no endpoint to serve, no Storage or Device, or no threads");
                return 1;
            }

            if (args.Length == 0)
                Debug.Print("nobody knows which volume the system was started from: none is mounted at /");
            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, dispatcher);
            // These two lines tell where it was when it does not end (#165).
            Debug.Print("flushing every volume");
            var flushed = requests.FlushAll();
            if (flushed != Status.Ok)
                Debug.Print("not everything could be flushed: " + ((ulong)flushed).ToString());
            Debug.Print("taking the volumes from their drivers");
            follower.Stop();
            Debug.Print("stopped");

            // Its other threads wait for ever, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        // Enough to serve while each of `volumes` keeps as many busy as it may.
        private static bool EnsureThreads(Endpoint endpoint, FileSystemDispatcher dispatcher, int volumes)
        {
            s_lock.Enter();
            var isEnough = true;
            while (isEnough && s_threads < SpareThreads + volumes * MountedVolume.MaxCalls)
            {
                isEnough = Thread.Start(() => IpcServer.Serve(endpoint, dispatcher), StackBytes) != null;
                s_threads += isEnough ? 1 : 0;
            }

            s_lock.Exit();
            if (!isEnough)
                Debug.Print("there are only " + s_threads + " threads to serve with");
            return isEnough;
        }
    }
}
