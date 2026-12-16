namespace System.Runtime
{
    // ILC emits the method under the given symbol name, so native code and the linker can call it.
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class RuntimeExportAttribute : Attribute
    {
        public RuntimeExportAttribute(string entry)
        {
            Entry = entry;
        }

        public string Entry { get; }
    }
}
