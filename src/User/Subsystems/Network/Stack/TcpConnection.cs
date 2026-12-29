#nullable enable
using System;
using DotKernel.Abi;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What has changed for the program that has a connection.</summary>
    [Flags]
    internal enum TcpEvents : byte
    {
        None = 0,

        /// <summary>There is something to read, or it is known that nothing more comes.</summary>
        Readable = 1 << 0,

        /// <summary>It is open, or there is room again for what is written.</summary>
        Writable = 1 << 1,
    }

    /// <summary>
    /// A connection of TCP (RFC 9293), with window scaling and timestamps (RFC 7323) and selective acknowledgments (RFC 2018). Segments that a
    /// stranger could have made up, as they do not fit exactly, change nothing (RFC 5961): the other side is asked, and that only so often.
    /// </summary>
    internal sealed class TcpConnection
    {
        private const ulong Second = StackState.Second;
        private const ulong OpeningTime = 180 * Second;
        private const ulong AnsweringTime = 60 * Second;    // a stranger's SYN, to which nothing more comes
        private const ulong SilenceTime = 100 * Second;
        private const ulong LingeringTime = 60 * Second;    // for old segments to vanish, or for the other side to finish
        private const ulong AcknowledgmentDelay = 40 * StackState.Millisecond;
        private const ulong TimestampLife = 24 * 24 * 3600 * Second;
        private const int MostChallenges = 10;              // in a second
        private const ulong QuestionWait = 75 * Second;
        private const int MostQuestions = 8;                // without an answer; one alone can be lost
        private const int DefaultSegment4 = 536;
        private const int DefaultSegment6 = 1220;
        private const int LeastSegment = 64;
        private const int TimestampSpace = TcpSegment.TimestampBytes + 2;
        private const int SynOptionBytes = 20;

        private readonly StackState _state;
        private readonly TcpWriter _writer;
        private readonly Ip _ip;
        private readonly TcpSender _sender;
        private readonly TcpReceiver _receiver;
        private readonly uint _timestampBase;
        private TcpEvents _events;
        private Stage _stage;
        private bool _hasTimestamps = true;
        private bool _hasScale = true;
        private bool _hasSelective = true;
        private int _theirSegment;
        private int _scale;                                 // of the other side's windows
        private uint _latestTimestamp;
        private ulong _latestTimestampAt;
        private long _acknowledged;                         // the last place that the other side was told
        private bool _mustAcknowledge;
        private int _unacknowledged;                        // segments
        private ulong _acknowledgeAt = StackState.Never;
        private ulong _endsAt = StackState.Never;
        private bool _finishedFirst;
        private bool _isAbandoned;
        private bool _wantsRoom;
        private Status _hint = Status.TimedOut;
        private ulong _challengesUntil;
        private int _challenges;
        private ulong _keepAlive;
        private ulong _heardAt;
        private int _questions;                             // whether anybody is there, since something came
        private ulong _askedAt;

        /// <param name="listener">Where it came in; null for one that this machine opens.</param>
        public TcpConnection(StackState state, Ip ip, TcpWriter writer, ChunkPool pool, ConnectionSecret secret, TcpKey key, TcpListener? listener)
        {
            _state = state;
            _ip = ip;
            _writer = writer;
            _sender = new TcpSender(state, pool);
            _receiver = new TcpReceiver(pool);
            Key = key;
            Listener = listener;
            secret.Begin(key, out var sequence, out _timestampBase);
            _sender.Begin(sequence);
            _endsAt = state.Now + (listener == null ? OpeningTime : AnsweringTime);
        }

        private enum Stage : byte
        {
            /// <summary>This side's SYN is on its way.</summary>
            Opening,

            /// <summary>Both are, and the other side's is here.</summary>
            Answering,
            Open,

            /// <summary>Both sides are done; old segments may still come.</summary>
            Lingering,
            Ended,
        }

        public TcpKey Key { get; }

        public TcpListener? Listener { get; }

        /// <summary>Called when the stack has done its work, with what happened since the last time.</summary>
        public Action<TcpEvents>? Changed { get; set; }

        public bool IsOpening => _stage < Stage.Open;

        public bool IsAnswering => _stage == Stage.Answering;

        public bool IsLingering => _stage == Stage.Lingering;

        /// <summary>Nothing more happens with it.</summary>
        public bool IsEnded => _stage == Stage.Ended;

        /// <summary>Why it broke; <see cref="Status.Ok"/> when it did not.</summary>
        public Status Failure { get; private set; }

        /// <summary>The other side has sent all.</summary>
        public bool IsReceivingDone => _receiver.IsFinished;

        /// <summary>This side has said that it writes nothing more.</summary>
        public bool IsFinishing => _sender.IsFinishing;

        /// <summary>How much can be read.</summary>
        public int Available => _receiver.Available;

        /// <summary>Everything that was written has arrived.</summary>
        public bool IsAllSent => _sender.Room == TcpSender.Capacity;

        /// <summary>After how long without a word to ask whether the other side is there (RFC 9293 §3.8.4); 0 for never.</summary>
        public ulong KeepAlive
        {
            get => _keepAlive;
            set
            {
                _keepAlive = value;
                _questions = 0;
            }
        }

        public bool IsPrompt
        {
            set
            {
                _sender.IsPrompt = value;
                Send();
            }
        }

        /// <summary>Sends the first segment.</summary>
        public void Open() => SendSynchronize();

        /// <summary>The first segment of a connection that somebody else opens.</summary>
        public void Answer(in TcpSegment segment)
        {
            Agree(segment);
            _stage = Stage.Answering;
            SendSynchronize();
        }

        public void Receive(in TcpSegment segment)
        {
            if (_stage == Stage.Ended)
                return;
            if (_stage == Stage.Opening)
            {
                ReceiveOpening(segment);
                return;
            }

            var at = _receiver.PlaceOf(segment.Sequence);
            if (!IsTimely(segment))
                return;
            if (!_receiver.IsAcceptable(at, segment.Length))
            {
                if (segment.Has(TcpFlags.Reset))
                    return;
                if (_stage == Stage.Lingering && segment.Has(TcpFlags.Finish))
                    _endsAt = _state.Now + LingeringTime;
                Challenge();
                return;
            }

            _heardAt = _state.Now;
            _questions = 0;
            if (segment.Has(TcpFlags.Reset))
            {
                if (at == _receiver.Next)
                    End(Status.PeerDied);
                else
                    Challenge();
                return;
            }

            if (segment.Has(TcpFlags.Synchronize))
            {
                Challenge();
                return;
            }

            if (!segment.Has(TcpFlags.Acknowledge))
                return;
            if (segment.HasTimestamps && at <= _acknowledged)
                Remember(segment);
            var acknowledged = _sender.PlaceOf(segment.Acknowledgment);
            if (_stage == Stage.Answering)
            {
                if (acknowledged != 1)
                {
                    _writer.Refuse(segment);
                    return;
                }

                // Without room for one more, the other side has to say it again.
                if (Listener != null && !Listener.TryAdd(this))
                    return;
                BeginSending(segment);
            }

            if (!_sender.IsPlausible(acknowledged))
            {
                Challenge();
                return;
            }

            if (acknowledged > _sender.Acknowledged)
                _ip.Confirm(_state, Key.Remote);
            _sender.Receive(acknowledged, (long)segment.Window << _scale, at, segment.Length == 0, segment.SackBlocks, Echoed(segment));
            if (_wantsRoom && _sender.Room >= Math.Min(TcpSender.Capacity / 4, 2 * _sender.Segment))
            {
                _wantsRoom = false;
                _events |= TcpEvents.Writable;
            }

            TakeData(at, segment);
            LookForEnd();
        }

        /// <summary>Somebody on the way says that a segment did not arrive.</summary>
        /// <returns>Whether it was one that is on its way.</returns>
        public bool Failed(uint sequence, IpFailure failure, int mtu)
        {
            var place = _sender.PlaceOf(sequence);
            if (place < _sender.Acknowledged || place >= _sender.Next || _stage == Stage.Ended)
                return false;
            if (failure == IpFailure.TooBig)
            {
                if (_stage >= Stage.Open)
                {
                    _sender.Shorten(SegmentFor(Math.Max(mtu, Key.Remote.IsV4 ? DefaultSegment4 + 40 : Ipv6.LeastMtu)));
                    Send();
                }

                return true;
            }

            // What is said of an open connection may pass, or be made up (RFC 5927). One that is being opened ends only when nobody will ever answer.
            if (_stage != Stage.Opening)
                return true;
            if (failure is IpFailure.PortUnreachable or IpFailure.ProtocolUnreachable or IpFailure.Prohibited)
                End(Status.PeerDied);
            else
                _hint = Status.NotFound;
            return true;
        }

        /// <summary>How much of it there was room for; <see cref="TcpEvents.Writable"/> comes when there is more.</summary>
        public int Write(ReadOnlySpan<byte> data)
        {
            if (_stage != Stage.Open && !IsOpening)
                return 0;
            var written = _sender.Write(data);
            _wantsRoom |= written < data.Length;
            Send();
            return written;
        }

        public int Read(Span<byte> into)
        {
            var length = _receiver.Read(into);
            if (length != 0 && _stage == Stage.Open && _receiver.HasNews(_sender.Segment, _hasScale ? TcpReceiver.Scale : 0))
            {
                _mustAcknowledge = true;
                Send();
            }

            return length;
        }

        /// <summary>Nothing more will be written. What was is still sent, and the other side can go on.</summary>
        public void Finish()
        {
            if (_stage == Stage.Ended)
                return;
            _finishedFirst |= !_receiver.IsFinished;
            _sender.Finish();
            Send();
        }

        /// <summary>
        /// The program is done with it. What was written is still sent; but when the other side sends what nobody will read, it is told so.
        /// </summary>
        public void Abandon()
        {
            Changed = null;
            _isAbandoned = true;
            if (IsEnded)
            {
                _receiver.Clear();
                return;
            }

            if (_stage == Stage.Opening)
                End(Status.Ok);
            else if (_receiver.Available != 0)
                Abort();
            else
                Finish();
            LookForEnd();
        }

        public void Abort()
        {
            if (_stage is Stage.Answering or Stage.Open)
                SendControl(TcpFlags.Reset | TcpFlags.Acknowledge, _sender.Next);
            End(Status.PeerDied);
        }

        /// <summary>It ends without a word, to make room.</summary>
        public void Forget() => End(Status.Ok);

        /// <summary>Whether the other side opens the next one while this one only waits for old segments (RFC 6191, RFC 9293 §3.6.1).</summary>
        public bool CanBeReplaced(in TcpSegment segment) =>
            _stage == Stage.Lingering && (segment.Flags & (TcpFlags.Synchronize | TcpFlags.Reset | TcpFlags.Acknowledge)) == TcpFlags.Synchronize
            && (_hasTimestamps && segment.HasTimestamps ? (int)(segment.Timestamp - _latestTimestamp) > 0 : (int)(segment.Sequence - _receiver.NextSequence) > 0);

        public ulong NextDeadline() => Math.Min(Math.Min(_sender.Deadline, AsksAt), Math.Min(_acknowledgeAt, _endsAt));

        // Only when nothing else would bring an answer.
        private ulong AsksAt => _keepAlive == 0 || _stage != Stage.Open || !_sender.IsIdle ? StackState.Never
            : _questions == 0 ? _heardAt + _keepAlive : _askedAt + Math.Min(_keepAlive, QuestionWait);

        public void Tick()
        {
            var now = _state.Now;
            if (now >= _endsAt)
            {
                End(IsOpening ? _hint : Status.TimedOut);
                return;
            }

            if (_sender.FailingSince != StackState.Never && now - _sender.FailingSince >= SilenceTime && !IsOpening)
            {
                Abort();
                Failure = Status.TimedOut;
                return;
            }

            if (now >= AsksAt)
            {
                if (_questions == MostQuestions)
                {
                    Abort();
                    Failure = Status.TimedOut;
                    return;
                }

                _questions++;
                _askedAt = now;
                // An old place, which has to be answered.
                SendControl(TcpFlags.Acknowledge, _sender.Next - 1);
            }

            if (now >= _sender.Deadline)
            {
                if (_sender.TimedOut())
                    // An old place, so that it has to be answered with the window.
                    SendControl(TcpFlags.Acknowledge, _sender.Acknowledged - 1);
                else if (IsOpening)
                    SendSynchronize();
                else if (_sender.IsBlackHole)
                    _sender.Shorten(SegmentFor(Key.Remote.IsV4 ? DefaultSegment4 + 40 : Ipv6.LeastMtu));
            }

            _mustAcknowledge |= now >= _acknowledgeAt;
            Send();
        }

        /// <summary>Sends what may be sent now.</summary>
        public void Send()
        {
            if (_stage is not (Stage.Open or Stage.Lingering))
                return;
            while (_sender.TryTakeNext(out var at, out var length, out var hasFinish))
            {
                _sender.Read(at, _writer.Data.Slice(0, length));
                var flags = TcpFlags.Acknowledge | (hasFinish ? TcpFlags.Finish : TcpFlags.None) | (length != 0 && _sender.HasNothingAfter(at + length) ? TcpFlags.Push : TcpFlags.None);
                var options = WriteTimestamps();
                Transmit(at, flags, options, length, isGathered: true);
            }

            _writer.Flush();

            if (_mustAcknowledge)
                SendControl(TcpFlags.Acknowledge, _sender.Next);
        }

        /// <summary>Tells the program what happened.</summary>
        public void Tell()
        {
            var events = _events;
            _events = TcpEvents.None;
            if (events != TcpEvents.None)
                Changed?.Invoke(events);
        }

        // Up to where the way takes packets, and what the other side takes; without the options that each segment has.
        private int SegmentFor(int mtu) => mtu - (Key.Remote.IsV4 ? 40 : Ipv6.HeaderBytes + TcpSegment.HeaderBytes) - (_hasTimestamps ? TimestampSpace : 0);

        private void ReceiveOpening(in TcpSegment segment)
        {
            var hasAcknowledgment = segment.Has(TcpFlags.Acknowledge);
            if (hasAcknowledgment && _sender.PlaceOf(segment.Acknowledgment) != 1)
            {
                _writer.Refuse(segment);
                return;
            }

            if (segment.Has(TcpFlags.Reset))
            {
                if (hasAcknowledgment)
                    End(Status.PeerDied);
                return;
            }

            if (!segment.Has(TcpFlags.Synchronize))
                return;
            Agree(segment);
            if (!hasAcknowledgment)
            {
                // Both sides open it at the same time.
                _stage = Stage.Answering;
                SendSynchronize();
                return;
            }

            BeginSending(segment);
            _mustAcknowledge = true;
            TakeData(1, segment);
        }

        // What both sides can do (RFC 7323, RFC 2018).
        private void Agree(in TcpSegment segment)
        {
            _receiver.Begin(segment.Sequence);
            _hasScale = segment.Scale >= 0;
            _scale = _hasScale ? segment.Scale : 0;
            _hasTimestamps = segment.HasTimestamps;
            _hasSelective = segment.IsSackAllowed;
            _theirSegment = segment.Mss == 0 ? Key.Remote.IsV4 ? DefaultSegment4 : DefaultSegment6 : segment.Mss;
            if (_hasTimestamps)
                Remember(segment);
        }

        private void BeginSending(in TcpSegment segment)
        {
            var mtu = _ip.MtuTo(Key.Remote);
            var own = SegmentFor(mtu == 0 ? Ipv6.LeastMtu : mtu);
            var theirs = _theirSegment - (_hasTimestamps ? TimestampSpace : 0);
            // A tiny one would only make this machine work.
            var length = Math.Max(Math.Min(own, theirs), LeastSegment);
            // The window in a SYN is never scaled.
            var window = segment.Has(TcpFlags.Synchronize) ? segment.Window : (long)segment.Window << _scale;
            _sender.HasSelective = _hasSelective;
            _sender.Synchronized(length, window, _receiver.PlaceOf(segment.Sequence));
            _stage = Stage.Open;
            _heardAt = _state.Now;
            _endsAt = StackState.Never;
            _events |= TcpEvents.Writable;
        }

        // Whether it is no old one that comes late (RFC 7323 §5).
        private bool IsTimely(in TcpSegment segment)
        {
            if (!_hasTimestamps || segment.Has(TcpFlags.Reset))
                return true;
            if (!segment.HasTimestamps)
                return false;
            if ((int)(segment.Timestamp - _latestTimestamp) >= 0 || _state.Now - _latestTimestampAt > TimestampLife)
                return true;
            Challenge();
            return false;
        }

        private void Remember(in TcpSegment segment)
        {
            _latestTimestamp = segment.Timestamp;
            _latestTimestampAt = _state.Now;
        }

        // How long ago what a segment answers was sent; a time that cannot be is not believed.
        private ulong Echoed(in TcpSegment segment)
        {
            if (!_hasTimestamps || segment.TimestampEcho == 0)
                return StackState.Never;
            var milliseconds = Timestamp() - segment.TimestampEcho;
            return milliseconds > SilenceTime / StackState.Millisecond ? StackState.Never : milliseconds * StackState.Millisecond;
        }

        private uint Timestamp() => _timestampBase + (uint)(_state.Now / StackState.Millisecond);

        private void TakeData(long at, in TcpSegment segment)
        {
            if (segment.Data.Length == 0 && !segment.Has(TcpFlags.Finish))
                return;
            var next = _receiver.Next;
            var isUrgent = _receiver.Take(at, segment.Data, segment.Has(TcpFlags.Finish));
            if (_receiver.Next != next)
            {
                _events |= TcpEvents.Readable;
                if (_isAbandoned && _receiver.Available != 0)
                {
                    Abort();
                    return;
                }
            }

            // Every second one is acknowledged, or else soon (RFC 9293 §3.8.6.3).
            _mustAcknowledge |= ++_unacknowledged >= 2;
            if (_acknowledgeAt == StackState.Never)
                _acknowledgeAt = _state.Now + AcknowledgmentDelay;
            // Each one that shows a gap is acknowledged by itself: the other side counts them (RFC 5681 §4.2).
            if (isUrgent)
                SendControl(TcpFlags.Acknowledge, _sender.Next);
        }

        private void LookForEnd()
        {
            if (_stage != Stage.Open || !_sender.IsFinished)
                return;
            if (!_receiver.IsFinished)
            {
                // The other side can go on for as long as it likes, unless nobody listens.
                if (_isAbandoned && _endsAt == StackState.Never)
                    _endsAt = _state.Now + LingeringTime;
                return;
            }

            if (!_finishedFirst)
            {
                End(Status.Ok);
                return;
            }

            _stage = Stage.Lingering;
            _endsAt = _state.Now + LingeringTime;
            _sender.Clear();
        }

        private void End(Status status)
        {
            if (_stage == Stage.Ended)
                return;
            // Both sides were done: nothing broke.
            Failure = _stage == Stage.Lingering ? Status.Ok : status;
            _stage = Stage.Ended;
            _endsAt = _acknowledgeAt = StackState.Never;
            _events |= TcpEvents.Readable | TcpEvents.Writable;
            _sender.Clear();
            if (Failure != Status.Ok || _isAbandoned)
                _receiver.Clear();
        }

        // Asks the other side whether that was from it, but not so often that a stranger can make this machine do it all day.
        private void Challenge()
        {
            if (_state.Now >= _challengesUntil)
            {
                _challengesUntil = _state.Now + Second;
                _challenges = 0;
            }

            if (_challenges++ < MostChallenges)
                SendControl(TcpFlags.Acknowledge, _sender.Next);
        }

        private void SendSynchronize()
        {
            var options = _writer.Options;
            options.Slice(0, SynOptionBytes).Fill(TcpSegment.NoOption);
            options[0] = TcpSegment.MssOption;
            options[1] = 4;
            var mtu = _ip.MtuTo(Key.Remote);
            Be.Write16(options.Slice(2), (mtu == 0 ? Ipv6.LeastMtu : mtu) - (Key.Remote.IsV4 ? 40 : Ipv6.HeaderBytes + TcpSegment.HeaderBytes));
            if (_hasSelective)
            {
                options[4] = TcpSegment.SackAllowedOption;
                options[5] = 2;
            }

            if (_hasTimestamps)
                WriteTimestamps(options.Slice(6));
            if (_hasScale)
            {
                options[17] = TcpSegment.ScaleOption;
                options[18] = 3;
                options[19] = TcpReceiver.Scale;
            }

            Transmit(0, TcpFlags.Synchronize | (IsAnswering ? TcpFlags.Acknowledge : TcpFlags.None), SynOptionBytes, 0);
        }

        private void SendControl(TcpFlags flags, long at)
        {
            var bytes = WriteTimestamps();
            if (_receiver.HasGap && _hasSelective)
            {
                var options = _writer.Options.Slice(bytes);
                var ranges = _receiver.WriteAhead(options.Slice(4), _hasTimestamps ? 3 : 4);
                options[0] = options[1] = TcpSegment.NoOption;
                options[2] = TcpSegment.SackOption;
                options[3] = (byte)(2 + (ranges * TcpSegment.SackBlockBytes));
                bytes += 4 + (ranges * TcpSegment.SackBlockBytes);
            }

            Transmit(at, flags, bytes, 0);
        }

        private int WriteTimestamps()
        {
            if (!_hasTimestamps)
                return 0;
            _writer.Options[0] = _writer.Options[1] = TcpSegment.NoOption;
            WriteTimestamps(_writer.Options.Slice(2));
            return TimestampSpace;
        }

        private void WriteTimestamps(Span<byte> option)
        {
            option[0] = TcpSegment.TimestampOption;
            option[1] = TcpSegment.TimestampBytes;
            Be.Write32(option.Slice(2), Timestamp());
            Be.Write32(option.Slice(6), _latestTimestamp);
        }

        private void Transmit(long at, TcpFlags flags, int optionBytes, int length, bool isGathered = false)
        {
            var isFirst = (flags & TcpFlags.Synchronize) != 0;
            var window = _stage == Stage.Opening ? (int)Math.Min(TcpReceiver.Capacity, ushort.MaxValue) : _receiver.Allow(_hasScale && !isFirst ? TcpReceiver.Scale : 0);
            var hasAcknowledgment = (flags & TcpFlags.Acknowledge) != 0;
            var acknowledgment = hasAcknowledgment ? _receiver.NextSequence : 0;
            if (isGathered)
                _writer.Gather(Key, _sender.SequenceOf(at), acknowledgment, flags, window, optionBytes, length);
            else
                _writer.Send(Key, _sender.SequenceOf(at), acknowledgment, flags, window, optionBytes, length);
            if (!hasAcknowledgment)
                return;
            _acknowledged = _receiver.Next;
            _mustAcknowledge = false;
            _unacknowledged = 0;
            _acknowledgeAt = StackState.Never;
        }
    }
}
