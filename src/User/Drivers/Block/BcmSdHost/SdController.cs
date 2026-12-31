#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Block.BcmSdHost
{
    /// <summary>
    /// The one slot of a Raspberry Pi (#133). Nothing on these boards says when a card goes in or out, so an idle card is asked every second whether it is there,
    /// and an empty slot whether it is still empty.
    /// </summary>
    internal sealed class SdController : IDiskController
    {
        /// <summary>The most in one request.</summary>
        public const int DataBytes = 64 * 1024;

        private const int LookMilliseconds = 1000;
        private const int Attempts = 3;

        private readonly SdHost _host;
        private readonly CompletionWait _wait;
        private readonly Action<int> _sleep;
        private readonly Action<string> _log;
        private readonly byte[] _data = new byte[DataBytes];
        private Disk? _disk;                    // under the gate, as is all below
        private SdCard? _leftAlone;             // ejected, and still in the slot

        /// <param name="wait">Without an interrupt; cancels what waits.</param>
        public SdController(SdHost host, CompletionWait wait, Action<int> sleep, Action<string> log)
        {
            _host = host;
            _wait = wait;
            _sleep = sleep;
            _log = log;
        }

        private Gate Gate { get; } = new Gate();

        public Status FindDisks(List<IDisk> disks)
        {
            Gate.Enter();
            Look(disks);
            Gate.Exit();
            return Status.Ok;
        }

        public Status WaitForChanges(List<IDisk> gone, List<IDisk> found)
        {
            while (_wait.Idle(LookMilliseconds))
            {
                Gate.Enter();
                if (_disk is { } disk)
                {
                    if (disk.IsGone || !disk.IsThere())
                    {
                        gone.Add(disk);
                        _disk = null;
                    }
                }
                else if (_leftAlone == null || _leftAlone.Check() != Status.Ok)
                {
                    // What took its place, if anything, is looked at when nobody uses the old one any more.
                    _leftAlone = null;
                    Look(found);
                }

                Gate.Exit();
                if (gone.Count + found.Count != 0)
                    return Status.Ok;
            }

            return Status.DeviceRemoved;
        }

        public int SlotOf(IDisk disk) => 0;

        public void PowerOff(IDisk disk)
        {
            Gate.Enter();
            if (_disk == disk)
            {
                _leftAlone = _disk.Card;
                _disk = null;
            }

            Gate.Exit();
        }

        // No board with this controller can sleep. If one did, a card would be found again as after any other failure.
        public void Suspend() => Gate.Enter();

        public void Resume() => Gate.Exit();

        public void Cancel() => _wait.Cancel();

        public void Stop(bool surprise)
        {
        }

        private void Look(List<IDisk> found)
        {
            var status = SdCard.Find(_host, _sleep, out var card);
            if (card == null)
            {
                if (status != Status.TimedOut)
                    _log("the card in the slot is none this can use: " + ((ulong)status).ToString());
                return;
            }

            _log("card " + card.Name + ", " + (card.Blocks >> 11).ToString() + " MiB" + (card.IsReadOnly ? ", read-only" : string.Empty));
            _disk = new Disk(this, card);
            found.Add(_disk);
        }

        /// <summary>One card, from when it was found until it goes.</summary>
        private sealed class Disk : IDisk
        {
            private readonly SdController _controller;

            public Disk(SdController controller, SdCard card)
            {
                _controller = controller;
                Card = card;
            }

            public SdCard Card { get; private set; }

            public bool IsGone { get; private set; }

            public ulong Blocks => Card.Blocks;

            public uint BlockBytes => SdHost.BlockBytes;

            public uint MaxBlocks => DataBytes / SdHost.BlockBytes;

            public bool IsReadOnly => Card.IsReadOnly;

            public Span<byte> Data => _controller._data;

            public Gate Gate => _controller.Gate;

            public Status Read(ulong block, uint count) => Try(() => Card.Read(block, Part(count)));

            public Status Write(ulong block, uint count) => Try(() => Card.Write(block, Part(count)));

            // A write is only over when the card has it.
            public Status Flush() => Try(Card.Check);

            public void Cancel() => _controller._wait.Cancel();

            public bool IsThere() => Try(Card.Check) != Status.DeviceRemoved;

            private Span<byte> Part(uint count) => Data.Slice(0, (int)count * SdHost.BlockBytes);

            // A card can miss a command. One that does not answer after a start either has gone, and so has one that is another.
            private Status Try(Func<Status> request)
            {
                var status = Status.DeviceRemoved;
                for (var i = 0; i < Attempts && !IsGone; i++)
                {
                    if (_controller._wait.IsCancelled)
                        return Status.DeviceRemoved;
                    status = request();
                    if (status == Status.Ok)
                        return status;
                    var found = SdCard.Find(_controller._host, _controller._sleep, out var card);
                    if (card == null && found == Status.TimedOut || card != null && !card.IsSameAs(Card))
                        IsGone = true;
                    else if (card != null)
                        Card = card;
                }

                return IsGone ? Status.DeviceRemoved : status;
            }
        }
    }
}
