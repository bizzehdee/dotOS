### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
DK0001 | DotOS.Memory | Error | KernelAllocationAnalyzer: allocation outside [KernelAllocates]
DK0002 | DotOS.Runtime | Error | KernelLanguageAnalyzer: [ThreadStatic] field
DK0003 | DotOS.Runtime | Error | KernelLanguageAnalyzer: generic virtual method
DK0004 | DotOS.Runtime | Error | KernelLanguageAnalyzer: variant type parameter
DK0005 | DotOS.Runtime | Error | KernelLanguageAnalyzer: catch clause
DK0006 | DotOS.Ordering | Error | KernelOrderingAnalyzer: volatile read outside the HAL, or a volatile field
DK0007 | DotOS.Safety | Error | SafeCodeAnalyzer: unsafe code in a safe project kind
DK0008 | DotOS.Safety | Error | LockFieldAnalyzer: a lock in a readonly field
DK2001 | DotOS.Drivers | Error | DriverAttributeAnalyzer: a [Driver] name or version the manifest refuses
DK2002 | DotOS.Drivers | Error | DriverAttributeAnalyzer: a malformed match value
DK2003 | DotOS.Drivers | Error | DriverAttributeAnalyzer: more than one [Driver] class
DK2004 | DotOS.Drivers | Error | DriverAttributeAnalyzer: a [Driver] class outside a Driver-kind project
