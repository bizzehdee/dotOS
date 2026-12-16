namespace System.Runtime.InteropServices
{
    // The C# compiler marks `ref readonly` returns and `in` parameters with this attribute (modreq).
    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    public sealed class InAttribute : Attribute
    {
    }
}
