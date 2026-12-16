using Internal.Runtime.CompilerHelpers;

namespace System
{
    public abstract class Delegate
    {
#pragma warning disable CS0169, CS0649
        // The NativeAOT runtime's delegate fields, names and order unchanged. ILC's generated delegate
        // constructors and Invoke stubs read them by name.
        private object _helperObject;
        private object _target;
        private IntPtr _methodPtr;
        private nint _extraFunctionPointerOrData;
#pragma warning restore CS0169, CS0649

        // ILC calls these by name to initialise a new delegate. They fail fast until M3 implements them.
        private void InitializeClosedStaticThunk(object firstParameter, IntPtr functionPointer, IntPtr functionPointerThunk) => FailFast.Now();
        private void InitializeOpenStaticThunk(object firstParameter, IntPtr functionPointer, IntPtr functionPointerThunk) => FailFast.Now();
        private void InitializeClosedInstance(object firstParameter, IntPtr functionPointer) => FailFast.Now();
        private void InitializeClosedInstanceSlow(object firstParameter, IntPtr functionPointer) => FailFast.Now();
    }

    public abstract class MulticastDelegate : Delegate
    {
    }
}
