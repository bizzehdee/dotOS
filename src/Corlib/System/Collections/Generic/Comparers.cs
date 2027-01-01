using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;

namespace System.Collections.Generic
{
    /// <summary>
    /// Equality for a type parameter (#44). ILC replaces <see cref="Create"/> per type (ComparerIntrinsics.cs, by these
    /// names): a string gets <see cref="StringEqualityComparer"/>, an enum <see cref="EnumEqualityComparer{T}"/>, a
    /// <c>Nullable</c> <see cref="NullableEqualityComparer{T}"/>, an <c>IEquatable</c> type <see cref="GenericEqualityComparer{T}"/>,
    /// anything else <see cref="ObjectEqualityComparer{T}"/>. The body below runs only for shared code it cannot specialise.
    /// </summary>
    public abstract class EqualityComparer<T> : IEqualityComparer<T>
    {
        public static EqualityComparer<T> Default { [Intrinsic] get; } = Create();

        [Intrinsic]
        private static EqualityComparer<T> Create() => new ObjectEqualityComparer<T>();

        public abstract bool Equals(T x, T y);

        public abstract int GetHashCode(T obj);
    }

    public sealed class GenericEqualityComparer<T> : EqualityComparer<T> where T : IEquatable<T>
    {
        public override bool Equals(T x, T y)
        {
            if (x != null)
                return y != null && x.Equals(y);
            return y == null;
        }

        public override int GetHashCode(T obj) => obj == null ? 0 : obj.GetHashCode();
    }

    public sealed class NullableEqualityComparer<T> : EqualityComparer<T?> where T : struct, IEquatable<T>
    {
        public override bool Equals(T? x, T? y)
        {
            if (x.HasValue)
                return y.HasValue && x.GetValueOrDefault().Equals(y.GetValueOrDefault());
            return !y.HasValue;
        }

        public override int GetHashCode(T? obj) => obj.HasValue ? obj.GetValueOrDefault().GetHashCode() : 0;
    }

    public sealed class ObjectEqualityComparer<T> : EqualityComparer<T>
    {
        public override bool Equals(T x, T y)
        {
            if (x != null)
                return y != null && x.Equals(y);
            return y == null;
        }

        public override int GetHashCode(T obj) => obj == null ? 0 : obj.GetHashCode();
    }

    public sealed class EnumEqualityComparer<T> : EqualityComparer<T> where T : struct, Enum
    {
        public override bool Equals(T x, T y) => Internal.IntrinsicSupport.EqualityComparerHelpers.EnumOnlyEquals(x, y);

        public override int GetHashCode(T obj) => obj.GetHashCode();
    }

    public sealed class StringEqualityComparer : EqualityComparer<string>
    {
        public override bool Equals(string x, string y) => string.Equals(x, y);

        public override int GetHashCode(string obj) => obj == null ? 0 : obj.GetHashCode();
    }

    /// <summary>Ordering for a type parameter (#44), chosen per type by ILC as <see cref="EqualityComparer{T}"/> is.</summary>
    public abstract class Comparer<T> : IComparer<T>
    {
        public static Comparer<T> Default { [Intrinsic] get; } = Create();

        [Intrinsic]
        private static Comparer<T> Create() => new ObjectComparer<T>();

        public abstract int Compare(T x, T y);
    }

    public sealed class GenericComparer<T> : Comparer<T> where T : IComparable<T>
    {
        public override int Compare(T x, T y)
        {
            if (x != null)
                return y != null ? x.CompareTo(y) : 1;
            return y != null ? -1 : 0;
        }
    }

    public sealed class NullableComparer<T> : Comparer<T?> where T : struct, IComparable<T>
    {
        public override int Compare(T? x, T? y)
        {
            if (x.HasValue)
                return y.HasValue ? x.GetValueOrDefault().CompareTo(y.GetValueOrDefault()) : 1;
            return y.HasValue ? -1 : 0;
        }
    }

    public sealed class ObjectComparer<T> : Comparer<T>
    {
        public override int Compare(T x, T y)
        {
            if (x == null)
                return y == null ? 0 : -1;
            if (y == null)
                return 1;
            if (x is IComparable comparable)
                return comparable.CompareTo(y);
            return FailFast.Because<int>(ExceptionKind.InvalidOperation, "Comparer: the type has no ordering");
        }
    }

    public sealed class EnumComparer<T> : Comparer<T> where T : struct, Enum
    {
        public override int Compare(T x, T y) => Internal.IntrinsicSupport.ComparerHelpers.EnumOnlyCompare(x, y);
    }
}

namespace Internal.IntrinsicSupport
{
    // ILC replaces these per enum type (NativeAotILProvider.cs) with a comparison of the underlying values. The bodies run
    // only if it does not.
    internal static class EqualityComparerHelpers
    {
        [System.Runtime.CompilerServices.Intrinsic]
        internal static bool EnumOnlyEquals<T>(T x, T y) where T : struct => Internal.Runtime.CompilerHelpers.FailFast.Because<bool>(ExceptionKind.Fatal, "enum equality not specialised");
    }

    internal static class ComparerHelpers
    {
        [System.Runtime.CompilerServices.Intrinsic]
        internal static int EnumOnlyCompare<T>(T x, T y) where T : struct => Internal.Runtime.CompilerHelpers.FailFast.Because<int>(ExceptionKind.Fatal, "enum comparison not specialised");
    }
}
