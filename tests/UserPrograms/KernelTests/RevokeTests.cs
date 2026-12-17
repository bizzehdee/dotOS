using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Tests.KernelTests
{
    /// <summary>
    /// revoke (#34): duplicates carry only the rights asked for; a duplicate without Duplicate or a revoke without Revoke is
    /// refused; revoking the original removes its duplicates and theirs and keeps the original; closing a middle
    /// capability moves its child up, where a later revoke still reaches it; a closed handle is invalid.
    /// </summary>
    internal static class RevokeTests
    {
        public static int Run()
        {
            // The initial thread capability, with every right, as the original.
            var original = Kernel.InitialHandle(StartInfo.ThreadHandle);
            var ok = true;

            ok &= Duplicate(original, Rights.Duplicate | Rights.Manage, out var child, "a duplicate of the original");
            ok &= Kernel.Check(RightsOf(child) == (Rights.Duplicate | Rights.Manage), "revoke: the duplicate's rights are not the ones asked for");
            ok &= Duplicate(child, Rights.All, out var grandchild, "a duplicate of the duplicate");
            ok &= Kernel.Check(RightsOf(grandchild) == (Rights.Duplicate | Rights.Manage), "revoke: a duplicate gained rights");
            ok &= Duplicate(grandchild, Rights.Manage, out var leaf, "a duplicate without Duplicate");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapDuplicate, out _, leaf, (ulong)Rights.All) == Status.MissingRights,
                "revoke: a capability without Duplicate was duplicated");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapRevoke, out _, child) == Status.MissingRights,
                "revoke: a capability without Revoke revoked");

            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapRevoke, out _, original) == Status.Ok, "revoke: revoking the original failed");
            ok &= Kernel.Check(!Valid(child) && !Valid(grandchild) && !Valid(leaf), "revoke: a derived capability survived the revoke");
            ok &= Kernel.Check(Valid(original), "revoke: the original did not survive its own revoke");

            // original -> middle -> last; close middle; revoke original reaches last.
            ok &= Duplicate(original, Rights.All, out var middle, "the middle capability");
            ok &= Duplicate(middle, Rights.All, out var last, "the last capability");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, middle) == Status.Ok, "revoke: closing the middle failed");
            ok &= Kernel.Check(!Valid(middle) && Valid(last), "revoke: closing the middle took its child with it");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapClose, out _, middle) == Status.InvalidHandle, "revoke: a closed handle closed again");
            ok &= Kernel.Check(Kernel.Call(SyscallNumber.CapRevoke, out _, original) == Status.Ok && !Valid(last),
                "revoke: the revoke did not reach the re-parented child");

            Debug.Print(ok ? "revoke: rights only shrank, revoke cascaded, close re-parented" : "revoke: failed");
            return ok ? 0 : 1;
        }

        private static bool Duplicate(ulong handle, Rights rights, out ulong duplicate, string what)
        {
            var ok = Kernel.Call(SyscallNumber.CapDuplicate, out duplicate, handle, (ulong)rights) == Status.Ok;
            if (!ok)
            {
                Debug.Print("revoke: this duplicate failed:");
                Debug.Print(what);
            }

            return ok;
        }

        private static Rights RightsOf(ulong handle) =>
            Kernel.Call(SyscallNumber.CapInfo, out var value, handle) == Status.Ok ? (Rights)(value >> 8) : Rights.None;

        private static bool Valid(ulong handle) => Kernel.Call(SyscallNumber.CapInfo, out _, handle) == Status.Ok;
    }
}
