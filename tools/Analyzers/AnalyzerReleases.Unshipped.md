### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
DK0001 | DotKernel.Memory | Error | KernelAllocationAnalyzer: allocation outside [KernelAllocates]
DK0002 | DotKernel.Runtime | Error | KernelLanguageAnalyzer: [ThreadStatic] field
DK0003 | DotKernel.Runtime | Error | KernelLanguageAnalyzer: generic virtual method
DK0004 | DotKernel.Runtime | Error | KernelLanguageAnalyzer: variant type parameter
DK0005 | DotKernel.Runtime | Error | KernelLanguageAnalyzer: catch clause
DK0006 | DotKernel.Ordering | Error | KernelOrderingAnalyzer: volatile read outside the HAL, or a volatile field
DK0007 | DotKernel.Safety | Error | SafeCodeAnalyzer: unsafe code in a safe project kind
DK2001 | DotKernel.Drivers | Error | DriverAttributeAnalyzer: a [Driver] name or version the manifest refuses
DK2002 | DotKernel.Drivers | Error | DriverAttributeAnalyzer: a malformed match value
DK2003 | DotKernel.Drivers | Error | DriverAttributeAnalyzer: more than one [Driver] class
DK2004 | DotKernel.Drivers | Error | DriverAttributeAnalyzer: a [Driver] class outside a Driver-kind project
