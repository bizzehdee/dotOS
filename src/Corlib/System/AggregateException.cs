using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

namespace System
{
    /// <summary>Several exceptions in one, from work that went on at the same time (#231).</summary>
    public class AggregateException : Exception
    {
        private readonly Exception[] _inner;

        public AggregateException() : this(null, new Exception[0])
        {
        }

        public AggregateException(string message) : this(message, new Exception[0])
        {
        }

        public AggregateException(string message, Exception innerException) : this(message, new[] { innerException })
        {
        }

        public AggregateException(params Exception[] innerExceptions) : this(null, innerExceptions)
        {
        }

        public AggregateException(IEnumerable<Exception> innerExceptions) : this(null, innerExceptions)
        {
        }

        public AggregateException(string message, IEnumerable<Exception> innerExceptions)
            : this(message, new List<Exception>(innerExceptions ?? throw new ArgumentNullException(nameof(innerExceptions))).ToArray())
        {
        }

        public AggregateException(string message, params Exception[] innerExceptions) : base(message, innerExceptions is { Length: > 0 } ? innerExceptions[0] : null)
        {
            if (innerExceptions == null)
                throw new ArgumentNullException(nameof(innerExceptions));
            _inner = new Exception[innerExceptions.Length];
            for (var i = 0; i < _inner.Length; i++)
                _inner[i] = innerExceptions[i] ?? throw new ArgumentException("an exception is null", nameof(innerExceptions));
        }

        public ReadOnlyCollection<Exception> InnerExceptions => new ReadOnlyCollection<Exception>(_inner);

        public override string Message
        {
            get
            {
                if (_inner.Length == 0)
                    return base.Message;
                var text = new StringBuilder(base.Message);
                foreach (var inner in _inner)
                    text.Append(" (").Append(inner.Message).Append(')');
                return text.ToString();
            }
        }

        internal override string DefaultMessage => "one or more exceptions were thrown";

        /// <summary>The exceptions in those within this one as well, in one.</summary>
        public AggregateException Flatten()
        {
            var all = new List<Exception>();
            AddTo(all);
            return new AggregateException(all);
        }

        private void AddTo(List<Exception> all)
        {
            foreach (var inner in _inner)
            {
                if (inner is AggregateException aggregate)
                    aggregate.AddTo(all);
                else
                    all.Add(inner);
            }
        }

        /// <summary>Throws those again that <paramref name="predicate"/> does not take.</summary>
        public void Handle(Func<Exception, bool> predicate)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));
            List<Exception> left = null;
            foreach (var inner in _inner)
            {
                if (predicate(inner))
                    continue;
                left ??= new List<Exception>();
                left.Add(inner);
            }

            if (left != null)
                throw new AggregateException(left);
        }

        public override Exception GetBaseException()
        {
            Exception first = this;
            while (first is AggregateException { _inner: { Length: 1 } inner })
                first = inner[0];
            return first;
        }
    }

    /// <summary>Something ended early because somebody wanted that.</summary>
    public class OperationCanceledException : Exception
    {
        public OperationCanceledException()
        {
        }

        public OperationCanceledException(string message) : base(message)
        {
        }

        public OperationCanceledException(string message, Exception innerException) : base(message, innerException)
        {
        }

        public OperationCanceledException(Threading.CancellationToken token) => CancellationToken = token;

        public OperationCanceledException(string message, Exception innerException, Threading.CancellationToken token) : base(message, innerException) => CancellationToken = token;

        public Threading.CancellationToken CancellationToken { get; }

        internal override string DefaultMessage => "the operation was cancelled";
    }
}

namespace System.Threading.Tasks
{
    public class TaskCanceledException : OperationCanceledException
    {
        public TaskCanceledException()
        {
        }

        public TaskCanceledException(string message) : base(message)
        {
        }

        public TaskCanceledException(string message, Exception innerException, CancellationToken token) : base(message, innerException, token)
        {
        }

        public TaskCanceledException(Task task) => Task = task;

        public Task Task { get; }

        internal override string DefaultMessage => "the task was cancelled";
    }
}
