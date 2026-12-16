using Internal.Runtime.CompilerHelpers;

namespace System
{
    public abstract class Delegate
    {
#pragma warning disable CS0169, CS0414, CS0649
        // The NativeAOT runtime's delegate fields, names and order unchanged. ILC's generated delegate
        // constructors and Invoke stubs read them by name.
        private object _helperObject;
        private object _target;
        private IntPtr _methodPtr;
        private nint _extraFunctionPointerOrData;
#pragma warning restore CS0169, CS0414, CS0649

        // NativeAOT marks a pointer to shared generic code with its instantiation argument with bit 1.
        private const nint FatPointerBit = 2;

        // ILC calls these by name to initialise a new delegate (dotnet/runtime v11.0.0, Delegate.cs). A
        // closed delegate needs its target; the runtime throws for null, and the kernel fails fast.
        private void InitializeClosedStaticThunk(object firstParameter, IntPtr functionPointer, IntPtr functionPointerThunk)
        {
            _extraFunctionPointerOrData = functionPointer;
            _helperObject = firstParameter;
            _methodPtr = functionPointerThunk;
            _target = this;
        }

        // Invoked by calling the thunk with the delegate's arguments and the delegate itself.
        private void InitializeOpenStaticThunk(object firstParameter, IntPtr functionPointer, IntPtr functionPointerThunk)
        {
            _target = this;
            _methodPtr = functionPointerThunk;
            _extraFunctionPointerOrData = functionPointer;
        }

        private void InitializeClosedInstance(object firstParameter, IntPtr functionPointer)
        {
            if (firstParameter == null)
                FailFast.Now();
            _methodPtr = functionPointer;
            _target = firstParameter;
        }

        // The general case, which in the runtime also handles generic methods behind fat pointers; the
        // kernel has none (no shared generic code over reference types reaches a delegate), so it fails fast.
        private void InitializeClosedInstanceSlow(object firstParameter, IntPtr functionPointer)
        {
            if (firstParameter == null || ((nint)functionPointer & FatPointerBit) != 0)
                FailFast.Now();
            _methodPtr = functionPointer;
            _target = firstParameter;
        }
    }

    public abstract class MulticastDelegate : Delegate
    {
    }
}
