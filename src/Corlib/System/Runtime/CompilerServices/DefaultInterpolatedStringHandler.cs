using System.Text;

namespace System.Runtime.CompilerServices
{
    /// <summary>Marks a type the compiler builds interpolated strings with (#44).</summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
    public sealed class InterpolatedStringHandlerAttribute : Attribute
    {
    }

    /// <summary>
    /// What the C# compiler builds <c>$"…{value,alignment:format}…"</c> strings with (#44): each hole is formatted as
    /// <see cref="StringBuilder.AppendFormat(string, object[])"/> would, invariant culture only. A value type is boxed to be
    /// formatted.
    /// </summary>
    [InterpolatedStringHandler]
    public ref struct DefaultInterpolatedStringHandler
    {
        private readonly StringBuilder _builder;

        public DefaultInterpolatedStringHandler(int literalLength, int formattedCount)
        {
            _builder = new StringBuilder(literalLength + formattedCount * 11);
        }

        public void AppendLiteral(string value) => _builder.Append(value);

        public void AppendFormatted<T>(T value) => _builder.AppendFormatted(value, default, 0);

        public void AppendFormatted<T>(T value, string format) => _builder.AppendFormatted(value, format.AsSpan(), 0);

        public void AppendFormatted<T>(T value, int alignment) => _builder.AppendFormatted(value, default, alignment);

        public void AppendFormatted<T>(T value, int alignment, string format) => _builder.AppendFormatted(value, format.AsSpan(), alignment);

        public void AppendFormatted(ReadOnlySpan<char> value) => _builder.Append(value);

        public void AppendFormatted(ReadOnlySpan<char> value, int alignment = 0, string format = null) => _builder.AppendPadded(value, alignment);

        public void AppendFormatted(string value) => _builder.Append(value);

        public void AppendFormatted(string value, int alignment = 0, string format = null) => _builder.AppendPadded(value.AsSpan(), alignment);

        public void AppendFormatted(object value, int alignment = 0, string format = null) => _builder.AppendFormatted(value, format.AsSpan(), alignment);

        public string ToStringAndClear()
        {
            var text = _builder.ToString();
            _builder.Clear();
            return text;
        }

        public override string ToString() => _builder.ToString();
    }
}
