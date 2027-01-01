using Internal.Runtime.CompilerHelpers;
using System.Runtime;
using System.Runtime.CompilerServices;

namespace DotKernel.Core.Rt
{
    // `new string(c, count)`: DotOS.Corlib's String.Ctor reaches here through [RuntimeImport]. A string
    // is laid out like a char array (component size 2, the length after the MethodTable pointer); its base
    // size also holds the terminating NUL, which the zeroed allocation provides.
    internal static unsafe class Strings
    {
        private const ulong CharactersOffset = 12;

        [RuntimeExport("DkNewString")]
        private static string NewString(char c, int count)
        {
            if (count == 0)
                return "";
            if (count < 0)
                RuntimeFailure.Throw(ExceptionKind.ArgumentOutOfRange, "negative string length");

            // Every string, a literal included, points at the one String MethodTable.
            var type = CastHelpers.TypeOf("");
            var text = Allocation.NewArray(type, count);
            var characters = (char*)(CastHelpers.AddressOf(text) + CharactersOffset);
            for (var i = 0; i < count; i++)
                characters[i] = c;
            return Unsafe.As<string>(text);
        }
    }
}
