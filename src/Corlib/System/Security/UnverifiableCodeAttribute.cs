namespace System.Security
{
    // The C# compiler marks every module compiled with unsafe code enabled with this attribute, when the corlib defines it
    // (#45). The signing tool refuses any module that carries it: that is how it knows an image was built under the safe
    // rules.
    [AttributeUsage(AttributeTargets.Module, AllowMultiple = true, Inherited = false)]
    public sealed class UnverifiableCodeAttribute : Attribute
    {
    }
}
