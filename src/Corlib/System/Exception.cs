namespace System
{
    /// <summary>
    /// What a program throws and catches (#120). There is no stack trace: images hold no names of methods. Messages are this library's own, in English.
    /// </summary>
    public class Exception
    {
        private readonly string _message;

        public Exception()
        {
        }

        public Exception(string message)
        {
            _message = message;
        }

        public Exception(string message, Exception innerException)
        {
            _message = message;
            InnerException = innerException;
        }

        public Exception InnerException { get; }

        public virtual string Message => _message ?? DefaultMessage;

        /// <summary>The message of one that was made without.</summary>
        internal virtual string DefaultMessage => "an exception was thrown";

        /// <summary>The exception that began it all: the innermost.</summary>
        public virtual Exception GetBaseException()
        {
            var first = this;
            while (first.InnerException != null)
                first = first.InnerException;
            return first;
        }

        public override string ToString() => InnerException == null ? Message : Message + " ---> " + InnerException.ToString();
    }

    public class ArgumentException : Exception
    {
        public ArgumentException()
        {
        }

        public ArgumentException(string message) : base(message)
        {
        }

        public ArgumentException(string message, string paramName) : base(message)
        {
            ParamName = paramName;
        }

        public ArgumentException(string message, Exception innerException) : base(message, innerException)
        {
        }

        public virtual string ParamName { get; }

        public override string Message => ParamName is not { Length: > 0 } ? base.Message : base.Message + " (Parameter '" + ParamName + "')";

        internal override string DefaultMessage => "an argument has a value that is not allowed";
    }

    public class ArgumentNullException : ArgumentException
    {
        public ArgumentNullException()
        {
        }

        public ArgumentNullException(string paramName) : base(null, paramName)
        {
        }

        public ArgumentNullException(string paramName, string message) : base(message, paramName)
        {
        }

        internal override string DefaultMessage => "an argument is null";
    }

    public class ArgumentOutOfRangeException : ArgumentException
    {
        public ArgumentOutOfRangeException()
        {
        }

        public ArgumentOutOfRangeException(string paramName) : base(null, paramName)
        {
        }

        public ArgumentOutOfRangeException(string paramName, string message) : base(message, paramName)
        {
        }

        internal override string DefaultMessage => "an argument is out of range";
    }

    public class InvalidOperationException : Exception
    {
        public InvalidOperationException()
        {
        }

        public InvalidOperationException(string message) : base(message)
        {
        }

        public InvalidOperationException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "the object is in a state that does not allow this";
    }

    public class ObjectDisposedException : InvalidOperationException
    {
        public ObjectDisposedException(string objectName)
        {
            ObjectName = objectName;
        }

        public string ObjectName { get; }

        internal override string DefaultMessage => "the object was disposed of";
    }

    public class NotSupportedException : Exception
    {
        public NotSupportedException()
        {
        }

        public NotSupportedException(string message) : base(message)
        {
        }

        public NotSupportedException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "this is not supported";
    }

    public class PlatformNotSupportedException : NotSupportedException
    {
        public PlatformNotSupportedException()
        {
        }

        public PlatformNotSupportedException(string message) : base(message)
        {
        }

        public PlatformNotSupportedException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "this platform does not support this";
    }

    public class NotImplementedException : Exception
    {
        public NotImplementedException()
        {
        }

        public NotImplementedException(string message) : base(message)
        {
        }

        public NotImplementedException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "this is not implemented";
    }

    public class IndexOutOfRangeException : Exception
    {
        public IndexOutOfRangeException()
        {
        }

        public IndexOutOfRangeException(string message) : base(message)
        {
        }

        public IndexOutOfRangeException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "an index is outside its array";
    }

    public class FormatException : Exception
    {
        public FormatException()
        {
        }

        public FormatException(string message) : base(message)
        {
        }

        public FormatException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "the text has the wrong form";
    }

    public class ArithmeticException : Exception
    {
        public ArithmeticException()
        {
        }

        public ArithmeticException(string message) : base(message)
        {
        }

        public ArithmeticException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "the calculation has no result";
    }

    public class OverflowException : ArithmeticException
    {
        public OverflowException()
        {
        }

        public OverflowException(string message) : base(message)
        {
        }

        public OverflowException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "a number is out of the range of its type";
    }

    public class DivideByZeroException : ArithmeticException
    {
        public DivideByZeroException()
        {
        }

        public DivideByZeroException(string message) : base(message)
        {
        }

        public DivideByZeroException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "a division by zero";
    }

    public class InvalidCastException : Exception
    {
        public InvalidCastException()
        {
        }

        public InvalidCastException(string message) : base(message)
        {
        }

        public InvalidCastException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "the object is not of that type";
    }

    public class ArrayTypeMismatchException : Exception
    {
        public ArrayTypeMismatchException()
        {
        }

        public ArrayTypeMismatchException(string message) : base(message)
        {
        }

        public ArrayTypeMismatchException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "the array holds another type";
    }

    public class NullReferenceException : Exception
    {
        public NullReferenceException()
        {
        }

        public NullReferenceException(string message) : base(message)
        {
        }

        public NullReferenceException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "a null reference was used";
    }

    public class OutOfMemoryException : Exception
    {
        public OutOfMemoryException()
        {
        }

        public OutOfMemoryException(string message) : base(message)
        {
        }

        public OutOfMemoryException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "out of memory";
    }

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

        internal override string DefaultMessage => "the operation was cancelled";
    }

    public class TimeoutException : Exception
    {
        public TimeoutException()
        {
        }

        public TimeoutException(string message) : base(message)
        {
        }

        public TimeoutException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "the operation took too long";
    }

    /// <summary>A static constructor threw. The type cannot be used from then on.</summary>
    public sealed class TypeInitializationException : Exception
    {
        public TypeInitializationException(string fullTypeName, Exception innerException) : base(null, innerException)
        {
            TypeName = fullTypeName ?? "";
        }

        /// <summary>Empty when the runtime throws it: images hold no names of types.</summary>
        public string TypeName { get; }

        internal override string DefaultMessage => "a static constructor failed";
    }
}

namespace System.Collections.Generic
{
    public class KeyNotFoundException : Exception
    {
        public KeyNotFoundException()
        {
        }

        public KeyNotFoundException(string message) : base(message)
        {
        }

        public KeyNotFoundException(string message, Exception innerException) : base(message, innerException)
        {
        }

        internal override string DefaultMessage => "the key is not in the dictionary";
    }
}
