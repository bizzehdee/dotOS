using System.Collections.Generic;
using Internal.Runtime.Threading;

namespace System.Threading
{
    /// <summary>Says whether somebody wants something to end early (#231).</summary>
    public readonly struct CancellationToken : IEquatable<CancellationToken>
    {
        private readonly CancellationTokenSource _source;

        internal CancellationToken(CancellationTokenSource source) => _source = source;

        public CancellationToken(bool canceled) => _source = canceled ? CancellationTokenSource.Canceled : null;

        public static CancellationToken None => default;

        public bool IsCancellationRequested => _source != null && _source.IsCancellationRequested;

        public bool CanBeCanceled => _source != null;

        public void ThrowIfCancellationRequested()
        {
            if (IsCancellationRequested)
                throw new OperationCanceledException(this);
        }

        /// <summary>Calls it when it is cancelled, on the thread that cancels; at once when that has happened.</summary>
        public CancellationTokenRegistration Register(Action callback)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));
            return _source == null ? default : _source.Register(callback, null, null, this);
        }

        public CancellationTokenRegistration Register(Action<object> callback, object state)
        {
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));
            return _source == null ? default : _source.Register(null, callback, state, this);
        }

        public bool Equals(CancellationToken other) => _source == other._source;

        public override bool Equals(object other) => other is CancellationToken token && Equals(token);

        public override int GetHashCode() => _source == null ? 0 : _source.GetHashCode();

        public static bool operator ==(CancellationToken left, CancellationToken right) => left.Equals(right);

        public static bool operator !=(CancellationToken left, CancellationToken right) => !left.Equals(right);
    }

    /// <summary>What <see cref="CancellationToken.Register(Action)"/> gives, to take it back.</summary>
    public readonly struct CancellationTokenRegistration : IDisposable, IEquatable<CancellationTokenRegistration>
    {
        private readonly CancellationCallback _callback;

        internal CancellationTokenRegistration(CancellationCallback callback, CancellationToken token)
        {
            _callback = callback;
            Token = token;
        }

        public CancellationToken Token { get; }

        /// <summary>False when it was called, or is about to be.</summary>
        public bool Unregister() => _callback != null && _callback.Source.Unregister(_callback);

        /// <summary>It is not called any more after this, and does not run any more, unless this is called from it.</summary>
        public void Dispose()
        {
            if (_callback != null && !_callback.Source.Unregister(_callback))
                _callback.Source.WaitFor(_callback);
        }

        public bool Equals(CancellationTokenRegistration other) => _callback == other._callback;

        public override bool Equals(object obj) => obj is CancellationTokenRegistration other && Equals(other);

        public override int GetHashCode() => _callback == null ? 0 : _callback.GetHashCode();
    }

    internal sealed class CancellationCallback
    {
        public CancellationTokenSource Source;
        public CancellationCallback Before;
        public CancellationCallback After;
        public Action Plain;
        public Action<object> WithState;
        public object State;
        public bool IsRegistered;

        public void Call()
        {
            if (Plain != null)
                Plain();
            else
                WithState(State);
        }
    }

    public class CancellationTokenSource : IDisposable
    {
        private const int NotCanceled = 0;
        private const int Running = 1;
        private const int Done = 2;

        internal static readonly CancellationTokenSource Canceled = new CancellationTokenSource { _state = Done };

        private Gate _gate;
        private CancellationCallback _last;             // the newest, which is called first
        private CancellationCallback _running;
        private object _runner;                         // who calls: something that only that thread has
        private int _state;
        private int _calls;                             // changes after each callback
        private Alarm _alarm;
        private CancellationTokenRegistration[] _links;

        [ThreadStatic]
        private static object t_self;

        public CancellationTokenSource()
        {
        }

        public CancellationTokenSource(int millisecondsDelay) => CancelAfter(millisecondsDelay);

        public bool IsCancellationRequested => Volatile.Read(ref _state) != NotCanceled;

        public CancellationToken Token => new CancellationToken(this);

        public static CancellationTokenSource CreateLinkedTokenSource(CancellationToken token1, CancellationToken token2) => CreateLinkedTokenSource(new[] { token1, token2 });

        public static CancellationTokenSource CreateLinkedTokenSource(params CancellationToken[] tokens)
        {
            if (tokens == null)
                throw new ArgumentNullException(nameof(tokens));
            var linked = new CancellationTokenSource();
            var links = new CancellationTokenRegistration[tokens.Length];
            for (var i = 0; i < tokens.Length; i++)
                links[i] = tokens[i].Register(linked.Cancel);
            linked._links = links;
            return linked;
        }

        public void Cancel() => Cancel(false);

        /// <param name="throwOnFirstException">Otherwise all callbacks run, and what they threw comes in one <see cref="AggregateException"/>.</param>
        public void Cancel(bool throwOnFirstException)
        {
            if (Interlocked.CompareExchange(ref _state, Running, NotCanceled) != NotCanceled)
                return;
            StopAlarm();
            List<Exception> failures = null;
            _runner = Self();
            try
            {
                while (true)
                {
                    _gate.Enter();
                    var callback = _last;
                    if (callback != null)
                        Unlink(callback);
                    Volatile.Write(ref _running, callback);
                    _gate.Exit();
                    if (callback == null)
                        break;
                    try
                    {
                        callback.Call();
                    }
                    catch (Exception failure) when (!throwOnFirstException)
                    {
                        failures ??= new List<Exception>();
                        failures.Add(failure);
                    }
                    finally
                    {
                        Volatile.Write(ref _running, null);
                        Interlocked.Add(ref _calls, 1);
                        Host.Wake(ref _calls, int.MaxValue);
                    }
                }
            }
            finally
            {
                _runner = null;
                Volatile.Write(ref _state, Done);
            }

            if (failures != null)
                throw new AggregateException(failures);
        }

        public void CancelAfter(int millisecondsDelay)
        {
            if (millisecondsDelay < Timeout.Infinite)
                throw new ArgumentOutOfRangeException(nameof(millisecondsDelay));
            if (IsCancellationRequested)
                return;
            StopAlarm();
            if (millisecondsDelay == Timeout.Infinite)
                return;
            var alarm = new Alarm(this);
            Volatile.Write(ref _alarm, alarm);
            Timers.Add(alarm, (ulong)millisecondsDelay);
        }

        /// <summary>Lets go of the sources it is linked with, and of its time.</summary>
        public void Dispose()
        {
            StopAlarm();
            var links = _links;
            _links = null;
            for (var i = 0; links != null && i < links.Length; i++)
                links[i].Dispose();
        }

        internal CancellationTokenRegistration Register(Action plain, Action<object> withState, object state, CancellationToken token)
        {
            var callback = new CancellationCallback { Source = this, Plain = plain, WithState = withState, State = state };
            _gate.Enter();
            // The thread that cancels takes its last look at the list under the gate, after it has said that it cancels.
            var isLate = _state != NotCanceled;
            if (!isLate)
            {
                callback.Before = _last;
                if (_last != null)
                    _last.After = callback;
                _last = callback;
                callback.IsRegistered = true;
            }

            _gate.Exit();
            if (!isLate)
                return new CancellationTokenRegistration(callback, token);
            callback.Call();
            return default;
        }

        internal bool Unregister(CancellationCallback callback)
        {
            _gate.Enter();
            var wasRegistered = callback.IsRegistered;
            if (wasRegistered)
                Unlink(callback);
            _gate.Exit();
            return wasRegistered;
        }

        internal void WaitFor(CancellationCallback callback)
        {
            if (_runner == Self())
                return;
            while (true)
            {
                var calls = Volatile.Read(ref _calls);
                if (Volatile.Read(ref _running) != callback)
                    return;
                var began = Pool.BeginWait();
                Host.SleepOn(ref _calls, calls, 0);
                Pool.EndWait(began);
            }
        }

        private static object Self() => t_self ??= new object();

        private void Unlink(CancellationCallback callback)
        {
            if (callback.Before != null)
                callback.Before.After = callback.After;
            if (callback.After != null)
                callback.After.Before = callback.Before;
            else
                _last = callback.Before;
            callback.Before = callback.After = null;
            callback.IsRegistered = false;
        }

        private void StopAlarm()
        {
            var alarm = Volatile.Read(ref _alarm);
            if (alarm == null)
                return;
            Volatile.Write(ref _alarm, null);
            Timers.Remove(alarm);
        }

        private sealed class Alarm : TimedWork
        {
            private readonly CancellationTokenSource _source;

            public Alarm(CancellationTokenSource source) => _source = source;

            internal override void Execute()
            {
                // Another delay may have taken its place while this one was on its way.
                if (Volatile.Read(ref _source._alarm) == this)
                    _source.Cancel();
            }
        }
    }

    public static class Timeout
    {
        public const int Infinite = -1;
    }
}
