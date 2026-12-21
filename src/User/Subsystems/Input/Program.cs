using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.InputSubsystem
{
    /// <summary>The Input subsystem (#56): serves <see cref="IInput"/> on the endpoint Init gave it until Init closes it.</summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("input: holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var service = InputService.TryCreate();
            if (!endpoint.IsValid || service == null)
            {
                Debug.Print("input: no endpoint to serve, or no notification for repeats");
                return 1;
            }

            var section = InitialHandles.Get(InitialHandles.FirstGrant + 1);
            if (section != 0)
                Thread.Start(() => FollowKeymap(service, new ConfigProxy(new Endpoint(section))));
            Debug.Print("input: serving");
            var status = IpcServer.Serve(endpoint, new InputDispatcher(service));
            Debug.Print("input: stopped");

            // Its helper thread waits for ever, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        // Its keymap setting (#60): read now, then again after each change to its Config section.
        private static void FollowKeymap(InputService service, ConfigProxy config)
        {
            var changed = Notification.Create(out var created);
            if (created != Status.Ok || config.Watch(changed.ForSignalling(out _)) != Status.Ok)
                return;
            while (true)
            {
                if (config.Get("keymap", out var keymap) == Status.Ok)
                    Debug.Print(service.UseKeymap(keymap) ? "input: keymap " + keymap : "input: no keymap called " + keymap);
                if (changed.Wait(out _) != Status.Ok)
                    return;
            }
        }
    }
}
