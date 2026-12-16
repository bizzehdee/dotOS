namespace System.Runtime
{
    // On an extern InternalCall method, ILC compiles each call as a direct call to the named symbol,
    // with no transition frame.
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class RuntimeImportAttribute : Attribute
    {
        public RuntimeImportAttribute(string entry)
        {
            Entry = entry;
        }

        public string Entry { get; }
    }
}
