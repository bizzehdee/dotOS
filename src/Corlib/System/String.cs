using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;

namespace System
{
    public sealed class String
    {
        // Field names, types and order are the runtime's string layout; ILC emits string literals with it.
#pragma warning disable CS0649
        private readonly int _stringLength;
        private char _firstChar;
#pragma warning restore CS0649

        // ILC compiles `new string(...)` to a call to the static Ctor with the same parameters; the
        // instance constructor itself is never called. Ctor fails fast until M3 provides allocation.
        [MethodImpl(MethodImplOptions.InternalCall)]
        public extern String(char c, int count);

        private static string Ctor(char c, int count) => FailFast.NotImplemented<string>();

        public int Length => _stringLength;

        public char this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_stringLength)
                    ThrowHelpers.ThrowIndexOutOfRangeException();
                return Unsafe.Add(ref _firstChar, index);
            }
        }

        public ref readonly char GetPinnableReference() => ref _firstChar;
    }
}
