using System.Runtime;

namespace DotKernel.Core.Rt
{
    /// <summary>
    /// The allocation helpers ILC calls for <c>new</c>, in a user program (#30); the shared helpers (<c>Strings</c>)
    /// call <see cref="NewArray"/> by this name, as in the kernel. The heap and GC arrive with M8; until then any
    /// allocation ends the program through <see cref="RuntimeFailure"/>. Literals and preinitialised statics need none.
    /// </summary>
    internal static unsafe class Allocation
    {
        [RuntimeExport("RhpNewFast")]
        internal static object NewObject(MethodTable* type) => Refuse();

        [RuntimeExport("RhpNewArrayFast")]
        internal static object NewArray(MethodTable* type, nint length) => Refuse();

        [RuntimeExport("RhpNewPtrArrayFast")]
        private static object NewPointerArray(MethodTable* type, nint length) => Refuse();

        private static object Refuse()
        {
            RuntimeFailure.Now("allocation needs the user heap, which arrives in M8");
            return null;
        }
    }
}
