namespace DotOS.User.Runtime.Exceptions
{
    internal enum ClauseKind
    {
        /// <summary><c>catch</c> of a type.</summary>
        Typed = 0,

        /// <summary><c>finally</c>.</summary>
        Fault = 1,

        /// <summary><c>catch</c> with <c>when</c>.</summary>
        Filter = 2,
    }

    internal unsafe struct Clause
    {
        public ClauseKind Kind;
        public ulong TryStart;
        public ulong TryEnd;
        public ulong Handler;

        /// <summary>For <see cref="ClauseKind.Filter"/>.</summary>
        public ulong Filter;

        /// <summary>For <see cref="ClauseKind.Typed"/>: the MethodTable.</summary>
        public byte* Type;
    }

    /// <summary>
    /// The exception clauses of a method, in the form that ILC writes them into <c>.dotnet_eh_table</c> (#120; the format is NativeAOT's, see <c>UnixNativeCodeManager.cpp</c> in
    /// <c>research/index.md</c>). A clause inside another comes before it. Pure: compiled into the user runtime and into tests/Host.
    /// </summary>
    internal unsafe struct MethodClauses
    {
        private const int KindMask = 0x03;                  // 0: a method; 1: a catch or finally; 2: a filter
        private const int HasClauses = 0x04;
        private const int FromOutside = 0x08;               // called by code that is not managed
        private const int HasAssociatedData = 0x10;

        private byte* _at;
        private uint _left;
        private ulong _methodStart;

        /// <summary>Whether only code outside the managed world calls it: nobody above can catch anything.</summary>
        public bool IsOutermost { get; private set; }

        /// <summary>Begins with the first clause of the method that <paramref name="method"/> is, or is a funclet of.</summary>
        public static MethodClauses Of(in CallFrameMethod method)
        {
            var clauses = default(MethodClauses);
            var at = method.Description;
            if (at == null)
                return clauses;
            clauses._methodStart = method.Start;
            if ((*at & KindMask) != 0)
            {
                // A funclet: where its method's description is, and how far it is from that method's start.
                clauses._methodStart = method.Start - (ulong)*(int*)(at + 5);
                at = at + 1 + *(int*)(at + 1);
            }

            var flags = *at++;
            clauses.IsOutermost = (flags & FromOutside) != 0;
            if ((flags & HasAssociatedData) != 0)
                at += 4;
            if ((flags & HasClauses) == 0)
                return clauses;
            clauses._at = at + *(int*)at;
            clauses._left = ReadNumber(ref clauses._at);
            return clauses;
        }

        public bool TryNext(out Clause clause)
        {
            clause = default;
            if (_left == 0)
                return false;
            _left--;
            clause.TryStart = _methodStart + ReadNumber(ref _at);
            var lengthAndKind = ReadNumber(ref _at);
            clause.Kind = (ClauseKind)(lengthAndKind & 3);
            clause.TryEnd = clause.TryStart + (lengthAndKind >> 2);
            clause.Handler = _methodStart + ReadNumber(ref _at);
            if (clause.Kind == ClauseKind.Typed)
            {
                clause.Type = _at + *(int*)_at;
                _at += 4;
            }
            else if (clause.Kind == ClauseKind.Filter)
            {
                clause.Filter = _methodStart + ReadNumber(ref _at);
            }

            return true;
        }

        // NativeFormat's unsigned numbers: how many of the lowest bits are 1 says how many bytes follow.
        private static uint ReadNumber(ref byte* at)
        {
            uint first = *at;
            uint value;
            if ((first & 1) == 0)
            {
                value = first >> 1;
                at += 1;
            }
            else if ((first & 2) == 0)
            {
                value = first >> 2 | (uint)at[1] << 6;
                at += 2;
            }
            else if ((first & 4) == 0)
            {
                value = first >> 3 | (uint)at[1] << 5 | (uint)at[2] << 13;
                at += 3;
            }
            else if ((first & 8) == 0)
            {
                value = first >> 4 | (uint)at[1] << 4 | (uint)at[2] << 12 | (uint)at[3] << 20;
                at += 4;
            }
            else
            {
                value = *(uint*)(at + 1);
                at += 5;
            }

            return value;
        }
    }
}
