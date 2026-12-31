#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Drivers.Block;

namespace DotOS.Drivers.Usb.Host
{
    /// <summary>What other threads have a controller's worker do, in order (#82).</summary>
    internal sealed class PostedWork
    {
        private readonly IUsbHost _host;
        private readonly Gate _gate = new Gate();
        private readonly Queue<Action> _posted = new Queue<Action>();     // under the gate

        public PostedWork(IUsbHost host) => _host = host;

        /// <summary>From any thread. Whoever posts wakes the worker.</summary>
        public void Add(Action what)
        {
            _gate.Enter();
            _posted.Enqueue(what);
            _gate.Exit();
            _host.Wake();
        }

        /// <summary>On the worker: all there is.</summary>
        public void Run()
        {
            while (true)
            {
                _gate.Enter();
                var isAny = _posted.TryDequeue(out var what);
                _gate.Exit();
                if (!isAny)
                    return;
                what!();
            }
        }
    }
}
