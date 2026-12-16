# PublishAot cannot compile against a custom system module

Established: 2026-12-16

With SDK 11.0.100, a project that sets `PublishAot=true` together with
`DisableImplicitFrameworkReferences=true` (needed so that nothing references the real BCL)
fails in the ILCompiler package's targets:

```
Microsoft.DotNet.ILCompiler.SingleEntry.targets(83,5): error : The ResolvedILCompilerPack
ItemGroup is required for target ImportRuntimeIlcPackageTarget
```

The SDK fills `ResolvedILCompilerPack` while it processes framework references. With
implicit framework references disabled, nothing fills it.

**Evidence:** `dotnet publish` of a scratch kernel project on 2026-12-16, with
`IlcSystemModule=DotKernel.Corlib`, `NativeLib=Static` and `RuntimeIdentifier=linux-x64`.

**Apply:** build the C# with `dotnet build`, and run `ilc` directly from the pinned package
(`build/lib/ilc.sh`). Do not try to bring `PublishAot` back without first re-checking this
on the SDK in use.
