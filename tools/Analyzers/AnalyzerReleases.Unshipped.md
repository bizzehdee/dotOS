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
DK3001 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSServices that the system refuses
DK3002 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSNetwork that the system refuses
DK3003 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSListen that the system refuses
DK3004 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSData that the system refuses
DK3005 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSMemoryMiB that the system refuses
DK3006 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSThreads that the system refuses
DK3007 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSCapabilities that the system refuses
DK3008 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSRestart that the system refuses
DK3009 | DotOS.Apps | Error | AppManifestAnalyzer: a value of DotOSSettings that the system refuses
DK3010 | DotOS.Apps | Error | AppManifestAnalyzer: a DotOS property that does not exist
