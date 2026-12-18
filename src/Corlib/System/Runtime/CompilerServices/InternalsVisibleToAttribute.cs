namespace System.Runtime.CompilerServices
{
    /// <summary>Lets a named assembly see this one's internal members (#45: the user runtime's raw calls, for trusted test programs).</summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
    public sealed class InternalsVisibleToAttribute : Attribute
    {
        public InternalsVisibleToAttribute(string assemblyName) => AssemblyName = assemblyName;

        public string AssemblyName { get; }
    }
}
