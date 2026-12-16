using System.Runtime;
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
        // instance constructor itself is never called. The kernel allocates it (Kernel/Core/Rt/Strings.cs).
        [MethodImpl(MethodImplOptions.InternalCall)]
        public extern String(char c, int count);

        // ILC calls Ctor as an ordinary method, so it needs a body: an extern here is left undefined.
        private static string Ctor(char c, int count) => NewString(c, count);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkNewString")]
        private static extern string NewString(char c, int count);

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
