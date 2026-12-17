namespace System.Runtime.CompilerServices
{
    // The modifier C# puts on a `volatile` field's type. The compiler refuses a `volatile` field (CS0518)
    // when the corlib lacks it.
    public static class IsVolatile
    {
    }
}
