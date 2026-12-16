namespace System
{
    public class Object
    {
        // Every object starts with a pointer to its MethodTable; ILC lays objects out on that assumption.
#pragma warning disable CS0169
        private IntPtr _methodTable;
#pragma warning restore CS0169
    }
}
