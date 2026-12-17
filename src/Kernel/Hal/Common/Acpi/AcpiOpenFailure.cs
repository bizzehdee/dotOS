namespace DotKernel.Hal.Acpi
{
    // Why AcpiTables.TryOpen refused the firmware's tables.
    internal enum AcpiOpenFailure
    {
        None,
        RsdpUnreadable,
        RsdpInvalid,
        RootUnreadable,
        RootInvalid,
    }
}
