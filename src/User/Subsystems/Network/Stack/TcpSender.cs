#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// What a connection sends, and sends again when it was lost (<see cref="SentSegments"/>). When the last ones are lost nothing tells of it, so the
    /// last is sent again soon (TLP, RFC 8985 §7), and everything when nothing comes back in time (RFC 6298). A side without selective
    /// acknowledgments repeats its last one (RFC 6582). Places are counted from this side's SYN, which is 0.
    /// </summary>
    internal sealed class TcpSender
    {
        public const int Capacity = 256 * 1024;

        private const int DuplicatesOfLoss = 3;
        private const int TimeoutsOfBlackHole = 3;
        private const ulong LeastTailWait = 10 * StackState.Millisecond;
        private const ulong MostAcknowledgmentDelay = 200 * StackState.Millisecond;

        private readonly StackState _state;
        private readonly ChunkBuffer _buffer;
        private readonly SentSegments _segments = new SentSegments();
        private uint _first;
        private long _written = 1;
        private long _finish = long.MaxValue;
        private long _window;                               // what the other side has room for, from Acknowledged on
        private long _mostWindow;
        private long _windowFrom;                           // the segment that the window was told in
        private long _windowIn;
        private Cubic _congestion = new Cubic(1, false);
        private ulong _reducedAt;
        private long _recovery;                             // until this is acknowledged it is the same loss
        private bool _isRecovering;                         // from a loss, not from a timeout: then the window stays
        private bool _mustRepeat;
        private int _duplicates;
        private int _timeouts;
        private Wait _waitsFor;
        private ulong _deadline = StackState.Never;
        private long _timed = -1;                           // without timestamps: how long this takes to be acknowledged is measured
        private ulong _timedAt;
        private ulong _lastSent;
        private bool _isTailDue;
        private long _tail;                                 // up to where a segment went that was to bring an answer; 0 without one
        private ulong _tailAt;
        private bool _isTailRepeated;
        private bool _isMeasured;                           // since then

        public TcpSender(StackState state, ChunkPool pool)
        {
            _state = state;
            _buffer = new ChunkBuffer(pool, Capacity);
        }

        /// <summary>What the time runs for.</summary>
        private enum Wait : byte
        {
            Acknowledgment,
            Tail,
            Room,
        }

        public RetransmissionTimer Timer { get; } = new RetransmissionTimer();

        /// <summary>The first place that was not acknowledged.</summary>
        public long Acknowledged { get; private set; }

        /// <summary>The first that was never sent.</summary>
        public long Next { get; private set; }

        /// <summary>The most data in a segment.</summary>
        public int Segment { get; private set; } = 1;

        public bool HasSelective { get; set; }

        /// <summary>Send what is there without waiting to fill a segment.</summary>
        public bool IsPrompt { get; set; }

        /// <summary>When something has to be sent again, or it has to be asked whether there is room.</summary>
        public ulong Deadline => Math.Min(_deadline, _segments.Deadline);

        /// <summary>Since when nothing that was sent has been acknowledged; <see cref="StackState.Never"/> when nothing is amiss.</summary>
        public ulong FailingSince { get; private set; } = StackState.Never;

        public bool IsFinishing => _finish != long.MaxValue;

        /// <summary>The program wrote no more than up to this place, so the other side need not wait for more either.</summary>
        public bool HasNothingAfter(long at) => at >= _written;

        /// <summary>All that was written has arrived, and what was not need not be.</summary>
        public bool IsIdle => Acknowledged == Next && HasNothingAfter(Next) && (!IsFinishing || IsFinished);

        /// <summary>The other side knows that nothing more comes.</summary>
        public bool IsFinished => Acknowledged > _finish;

        public int Room => (int)(Capacity - (_written - Acknowledged));

        /// <summary>Whether long segments seem to vanish without a word: then shorter ones may pass (RFC 4821 §7.7).</summary>
        public bool IsBlackHole => _timeouts >= TimeoutsOfBlackHole && _waitsFor != Wait.Room;

        public uint SequenceOf(long place) => _first + (uint)place;

        public long PlaceOf(uint sequence) => Acknowledged + (int)(sequence - SequenceOf(Acknowledged));

        /// <summary>The SYN goes out, for the first time.</summary>
        public void Begin(uint sequence)
        {
            _first = sequence;
            Next = 1;
            _timed = 0;
            _timedAt = _state.Now;
            _deadline = _state.Now + Timer.Wait;
        }

        /// <summary>The SYN arrived.</summary>
        public void Synchronized(int segment, long window, long at)
        {
            if (_timed == 0)
                Measured(_state.Now - _timedAt);
            _timed = -1;
            _congestion = new Cubic(segment, _timeouts != 0);
            _timeouts = 0;
            Segment = segment;
            Acknowledged = _recovery = 1;
            _window = _mostWindow = window;
            _windowFrom = at;
            _windowIn = 1;
            _deadline = FailingSince = StackState.Never;
        }

        /// <summary>How much of it there was room for.</summary>
        public int Write(ReadOnlySpan<byte> data)
        {
            if (IsFinishing)
                return 0;
            var length = Math.Min(data.Length, Room);
            if (!_buffer.TryWrite(_written, data.Slice(0, length)))
                return 0;
            _written += length;
            return length;
        }

        public void Finish()
        {
            if (!IsFinishing)
                _finish = _written;
        }

        /// <summary>Whether an acknowledgment is for something that can have been sent lately (RFC 5961 §5).</summary>
        public bool IsPlausible(long place) => place <= Next && place >= Acknowledged - _mostWindow;

        /// <param name="at">Where in the other side's stream the segment is.</param>
        /// <param name="isBare">It has nothing else to say, so it can be about something that is missing.</param>
        /// <param name="echoed">How long ago what it answers was sent, by its timestamp; <see cref="StackState.Never"/> without one.</param>
        public void Receive(long acknowledged, long window, long at, bool isBare, ReadOnlySpan<byte> selective, ulong echoed)
        {
            if (acknowledged < Acknowledged)
                return;
            var isSameWindow = window == _window;
            if (_windowFrom < at || (_windowFrom == at && _windowIn <= acknowledged))
            {
                _window = window;
                _windowFrom = at;
                _windowIn = acknowledged;
                _mostWindow = Math.Max(_mostWindow, window);
            }

            if (_waitsFor == Wait.Room)
            {
                FailingSince = StackState.Never;            // somebody is there
                if (_window != 0)
                    WaitForAcknowledgment();
            }

            // First what is in order: the rest would look as if it had passed it.
            var isAdvance = acknowledged > Acknowledged;
            if (isAdvance)
                Advance(acknowledged, echoed);
            var hasNews = TakeSelective(selective);
            if (hasNews && _waitsFor == Wait.Tail)
                WaitForAcknowledgment();
            if (!isAdvance && isBare && isSameWindow && !hasNews && Next > Acknowledged)
                Repeated();
            FindLost();
            LookAtTail(acknowledged, echoed);
        }

        /// <summary>Takes the next segment that may be sent now; false when there is none.</summary>
        public bool TryTakeNext(out long at, out int length, out bool hasFinish)
        {
            hasFinish = false;
            if (Next == Acknowledged && _lastSent + Timer.Wait < _state.Now)
                _congestion.Rested();
            var isTail = _isTailDue;
            _isTailDue = false;
            var free = _congestion.Window - InFlight();
            if (_segments.TryFindLost(Segment, out at, out length) && (_mustRepeat || length <= free))
            {
                _mustRepeat = false;
                SendAgain(at, ref length, out hasFinish);
                return true;
            }

            at = Next;
            if (TryFindNew(isTail ? long.MaxValue : free, out length))
            {
                _segments.Add(at, at + length, _state.Now);
                Next = at + length;
                if (_timed < 0)
                {
                    _timed = Next;
                    _timedAt = _state.Now;
                }

                hasFinish = CutFinish(at, ref length);
                _lastSent = _state.Now;
                if (isTail)
                    TailSent(isRepeated: false);
                else
                    WaitForTail();
                return true;
            }

            if (!isTail || _segments.Count == 0 || _segments.Last.State != SentState.Travelling)
                return false;
            var last = _segments.Last;
            at = Math.Max(last.From, last.To - Segment);
            if (at != last.From)
                return false;                               // the way became shorter; the timeout sees to it
            length = (int)last.Length;
            SendAgain(at, ref length, out hasFinish);
            TailSent(isRepeated: true);
            return true;
        }

        public void Read(long at, Span<byte> into) => _buffer.Read(at, into);

        /// <summary><see cref="Deadline"/> has come.</summary>
        /// <returns>Whether the other side is to be asked for its window, with a segment that it has to answer.</returns>
        public bool TimedOut()
        {
            if (_state.Now < _deadline)
            {
                FindLost();
                return false;
            }

            if (FailingSince == StackState.Never)
                FailingSince = _state.Now;
            if (_waitsFor == Wait.Tail)
            {
                _isTailDue = true;
                WaitForAcknowledgment();
                return false;
            }

            Timer.BackOff();
            _deadline = _state.Now + Timer.Wait;
            _timed = -1;
            _timeouts++;
            if (_waitsFor == Wait.Room || Acknowledged == 0)
                return _waitsFor == Wait.Room;
            _congestion.TimedOut(Next - Acknowledged, _timeouts == 1);
            RepeatAll();
            return false;
        }

        /// <summary>The way takes only shorter ones: what is on its way is sent again in such.</summary>
        public void Shorten(int segment)
        {
            if (segment >= Segment)
                return;
            Segment = segment;
            if (Next > Acknowledged)
                RepeatAll();
        }

        public void Clear()
        {
            _buffer.Clear();
            _segments.Clear();
            _deadline = StackState.Never;
        }

        private void Advance(long acknowledged, ulong echoed)
        {
            var bytes = acknowledged - Acknowledged;
            var wasFull = InFlight() + Segment >= _congestion.Window || Acknowledged < _recovery;
            if (echoed != StackState.Never)
                Measured(echoed);
            else if (_timed >= 0 && acknowledged >= _timed)
                Measured(_state.Now - _timedAt);
            if (_timed >= 0 && acknowledged >= _timed)
                _timed = -1;
            Acknowledged = acknowledged;
            _segments.Acknowledge(acknowledged, _state.Now, echoed);
            _buffer.Release(Math.Min(acknowledged, _written));
            _timeouts = 0;
            _duplicates = 0;
            FailingSince = StackState.Never;
            if (_isRecovering && acknowledged < _recovery)
            {
                WaitForAcknowledgment();
                if (HasSelective)
                    return;
                // The next one is missing too (RFC 6582 §3.2).
                _segments.LoseFirst();
                _mustRepeat = true;
                return;
            }

            _isRecovering = false;
            _congestion.Acknowledged(bytes, wasFull, _state.Now, Timer.RoundTrip);
            WaitForTail();
        }

        // Whether the other side has something that it did not have before.
        private bool TakeSelective(ReadOnlySpan<byte> blocks)
        {
            var hasNews = false;
            for (; HasSelective && blocks.Length >= TcpSegment.SackBlockBytes; blocks = blocks.Slice(TcpSegment.SackBlockBytes))
            {
                var from = PlaceOf(Be.Read32(blocks));
                var to = PlaceOf(Be.Read32(blocks.Slice(4)));
                if (from >= Acknowledged && from < to && to <= Next)
                    hasNews |= _segments.Arrive(from, to, _state.Now);
            }

            return hasNews;
        }

        // The same acknowledgment again: something arrived, but not the next.
        private void Repeated()
        {
            if (_tail != 0 && Acknowledged >= _tail)
                _tail = 0;                                  // both arrived, nothing was lost
            if (HasSelective || ++_duplicates != DuplicatesOfLoss || Acknowledged < _recovery)
                return;
            _segments.LoseFirst();
            Reduce();
        }

        private void FindLost()
        {
            if (!HasSelective || !_segments.FindLost(_state.Now, Timer.RoundTrip, Acknowledged < _recovery, out var isRepeated))
                return;
            // The same loss counts once, but one of what was sent again is another (RFC 5681 §4.3).
            if (Acknowledged >= _recovery || (isRepeated && _state.Now - _reducedAt > Timer.RoundTrip))
                Reduce();
        }

        private void Reduce()
        {
            _congestion.Lost(Next - Acknowledged);
            _reducedAt = _state.Now;
            _recovery = Next;
            _isRecovering = true;
            _mustRepeat = true;
            _tail = 0;
            WaitForAcknowledgment();
        }

        private void RepeatAll()
        {
            _segments.LoseAll();
            _duplicates = 0;
            _isRecovering = false;
            _recovery = Next;
            _mustRepeat = true;
            _tail = 0;
        }

        // Whether what was sent last was lost, and sending it again has mended it (RFC 8985 §7.4.2).
        private void LookAtTail(long acknowledged, ulong echoed)
        {
            if (_tail == 0 || acknowledged < _tail)
                return;
            // Its timestamp tells which of the two is answered; without one, only more that arrives does.
            var wasLost = echoed != StackState.Never ? echoed <= _state.Now - _tailAt + StackState.Millisecond : acknowledged > _tail;
            if (_isTailRepeated && !wasLost && echoed == StackState.Never)
                return;
            _tail = 0;
            if (!_isTailRepeated || !wasLost)
                return;
            _congestion.Lost(_congestion.Window);
            _reducedAt = _state.Now;
        }

        // Each repeated acknowledgment stands for a segment that arrived.
        private long InFlight() => HasSelective ? _segments.Travelling : Math.Max(0, _segments.Travelling - ((long)_duplicates * Segment));

        // How much that was never sent may go now.
        private bool TryFindNew(long free, out int length)
        {
            var end = IsFinishing ? _finish + 1 : _written;
            var allowed = Acknowledged + _window - Next;
            length = (int)Math.Min(end - Next, Segment);
            if (length <= 0 || _segments.IsFull)
                return false;
            if (length > allowed)
            {
                // Not for a few bytes (RFC 9293 §3.8.6.2.1), and never past the window.
                var isWorthIt = allowed > 0 && allowed >= _mostWindow / 2;
                if (Next == Acknowledged && !isWorthIt)
                    WaitForRoom();
                if (!isWorthIt)
                    return false;
                length = (int)allowed;
            }

            // A short one waits for the answer to what is on its way, as more may come to fill it (RFC 9293 §3.7.4).
            return length <= free && (length == Segment || Next == Acknowledged || IsPrompt || IsFinishing);
        }

        private void SendAgain(long at, ref int length, out bool hasFinish)
        {
            _segments.Repeat(at, length, _state.Now);
            _timed = -1;                                    // it could be either that is acknowledged
            hasFinish = CutFinish(at, ref length);
            _lastSent = _state.Now;
            if (_deadline == StackState.Never)
                WaitForAcknowledgment();
        }

        // The end takes a place in the stream, but is no data.
        private bool CutFinish(long at, ref int length)
        {
            if (at + length <= _finish)
                return false;
            length--;
            return true;
        }

        private void Measured(ulong time)
        {
            Timer.Measured(time);
            _isMeasured = true;
        }

        private void WaitForAcknowledgment()
        {
            _waitsFor = Wait.Acknowledgment;
            _deadline = Next > Acknowledged ? _state.Now + Timer.Wait : StackState.Never;
        }

        // When only the last ones are lost, sending something brings the answer that shows it.
        private void WaitForTail()
        {
            if (!HasSelective || !_isMeasured || _tail != 0 || Acknowledged < _recovery || _segments.HasArrived || Next == Acknowledged)
            {
                if (_waitsFor != Wait.Acknowledgment || _deadline == StackState.Never || Next == Acknowledged)
                    WaitForAcknowledgment();
                return;
            }

            _waitsFor = Wait.Tail;
            var wait = Math.Max((long)(2 * Timer.RoundTrip), (long)LeastTailWait) + (_segments.Count == 1 ? (long)MostAcknowledgmentDelay : 0);
            _deadline = _state.Now + Math.Min((ulong)wait, Timer.Wait);
        }

        private void TailSent(bool isRepeated)
        {
            _tail = Next;
            _tailAt = _state.Now;
            _isTailRepeated = isRepeated;
            _isMeasured = false;
            WaitForAcknowledgment();
        }

        private void WaitForRoom()
        {
            if (_waitsFor == Wait.Room)
                return;
            _waitsFor = Wait.Room;
            _deadline = _state.Now + Timer.Wait;
        }
    }
}
