using System.Runtime;
using System.Runtime.CompilerServices;
using Internal.Runtime;

namespace System
{
    /// <summary>Delegates with several targets (#218), and so C#'s events. None of them ever changes: adding and removing makes another.</summary>
    public abstract partial class Delegate
    {
        // The first of ILC's thunks: it calls each Value of the Wrapper array in _helperObject, as many as _extraFunctionPointerOrData says, and gives the last one's result
        // (dotnet/runtime v11.0.1, DelegateThunks.cs). It finds both names by reading them here.
        private protected const int MulticastThunk = 0;

        private struct Wrapper
        {
            public Delegate Value;
        }

        /// <summary>What calls the first, then the second; either may be null.</summary>
        public static Delegate Combine(Delegate a, Delegate b)
        {
            if (a == null || b == null)
                return a ?? b;
            var first = a.Count;
            var all = new Wrapper[first + b.Count];
            for (var i = 0; i < all.Length; i++)
                all[i].Value = i < first ? a.At(i) : b.At(i - first);
            return a.WithTargets(all);
        }

        /// <summary>Without the last place in which <paramref name="source"/> has all of <paramref name="value"/>; null when nothing is left.</summary>
        public static Delegate Remove(Delegate source, Delegate value)
        {
            if (source == null || value == null)
                return source;
            var count = value.Count;
            for (var from = source.Count - count; from >= 0; from--)
            {
                var same = 0;
                while (same < count && source.At(from + same).Equals(value.At(same)))
                    same++;
                if (same != count)
                    continue;
                var left = new Wrapper[source.Count - count];
                for (var i = 0; i < left.Length; i++)
                    left[i].Value = source.At(i < from ? i : i + count);
                return left.Length == 0 ? null : left.Length == 1 ? left[0].Value : source.WithTargets(left);
            }

            return source;
        }

        /// <summary>The same method of the same object, or the same ones in the same order.</summary>
        public override bool Equals(object obj)
        {
            if (this == obj)
                return true;
            if (obj is not Delegate other || !IsSameType(other) || other.Count != Count)
                return false;
            if (_helperObject is Wrapper[])
            {
                for (var i = 0; i < Count; i++)
                {
                    if (!At(i).Equals(other.At(i)))
                        return false;
                }

                return other._helperObject is Wrapper[];
            }

            // One that is called through a thunk is its own target.
            return _helperObject == other._helperObject && _methodPtr == other._methodPtr && _extraFunctionPointerOrData == other._extraFunctionPointerOrData
                && (_target == this ? other._target == other : _target == other._target);
        }

        public override int GetHashCode() => _helperObject is Wrapper[] all ? all[0].Value.GetHashCode()
            : _methodPtr.GetHashCode() ^ _extraFunctionPointerOrData.GetHashCode() ^ (_target == this ? 0 : RuntimeHelpers.GetHashCode(_target));

        private int Count => _helperObject is Wrapper[] all ? all.Length : 1;

        private Delegate At(int index) => _helperObject is Wrapper[] all ? all[index].Value : this;

        private unsafe bool IsSameType(Delegate other) => MethodTable.OfObject(this) == MethodTable.OfObject(other);

        private unsafe Delegate WithTargets(Wrapper[] all)
        {
            var made = Unsafe.As<Delegate>(New(MethodTable.OfObject(this)));
            made._methodPtr = GetThunk(MulticastThunk);
            made._target = made;
            made._helperObject = all;
            made._extraFunctionPointerOrData = all.Length;
            return made;
        }

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("RhpNewFast")]
        private static extern unsafe object New(MethodTable* type);
    }
}
