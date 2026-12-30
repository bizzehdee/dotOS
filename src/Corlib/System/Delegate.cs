using System.Runtime;
using System.Runtime.CompilerServices;
using Internal.Runtime.CompilerHelpers;

namespace System
{
    public abstract partial class Delegate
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

        // The thunks ILC generates in every delegate type, by index (dotnet/runtime v11.0.1, Delegate.cs). A closed delegate
        // over shared generic code (a lambda in a generic method, #44) calls its target through this one.
        private protected const int ClosedInstanceThunkOverGenericMethod = 3;

        // ILC overrides this in each delegate type it compiles, returning the address of the thunk asked for.
        private protected virtual IntPtr GetThunk(int whichThunk)
        {
            FailFast.Now();
            return default;
        }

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

        // A delegate to an interface method (#44): the method is found for the target's type through the dispatch cell, as an
        // interface call would find it (Core/Rt/InterfaceDispatch.cs, RhpDispatchResolve).
        private void InitializeClosedInstanceToInterface(object firstParameter, IntPtr dispatchCell)
        {
            if (firstParameter == null)
                FailFast.Now();
            _methodPtr = ResolveDispatch(firstParameter, dispatchCell);
            _target = firstParameter;
        }

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("RhpDispatchResolve")]
        private static extern IntPtr ResolveDispatch(object obj, IntPtr cell);

        // The general case, which also handles generic methods behind fat pointers (#44): such a delegate calls ILC's thunk,
        // which takes the target from _helperObject and the fat pointer from _extraFunctionPointerOrData. The kernel has
        // none (no shared generic code over reference types reaches a delegate there).
        private void InitializeClosedInstanceSlow(object firstParameter, IntPtr functionPointer)
        {
            if (firstParameter == null)
                FailFast.Now();
            if (((nint)functionPointer & FatPointerBit) == 0)
            {
                _methodPtr = functionPointer;
                _target = firstParameter;
                return;
            }

            _target = this;
            _methodPtr = GetThunk(ClosedInstanceThunkOverGenericMethod);
            _extraFunctionPointerOrData = functionPointer;
            _helperObject = firstParameter;
        }
    }

    public abstract class MulticastDelegate : Delegate
    {
    }
}
