namespace System
{
    public struct Nullable<T> where T : struct
    {
        // The runtime's field names: ILC reads `value` by name to record where the value sits in a boxed
        // Nullable (EETypeBuilderHelpers.ComputeFlagsEx), and fails with a null reference if it is missing.
        private readonly bool hasValue;
        private readonly T value;

        public Nullable(T value)
        {
            hasValue = true;
            this.value = value;
        }

        public bool HasValue => hasValue;

        public T GetValueOrDefault() => value;
    }
}
