# Test locally packed NuGet packages with a scratch cache that reads the machine's cache as a source

Established: 2026-12-18

Restoring a test version of a package into the machine's global packages folder leaves it there for good, and reusing a
version number serves the stale copy. `SdkTests` (#47) packs at a unique version into a scratch folder, sets
`NUGET_PACKAGES` to a scratch directory, and writes a `nuget.config` with `<clear />`, the scratch feed, and the machine's
global packages folder as a **source** (its `id/version/*.nupkg` layout is a valid local feed). Everything else (xUnit,
the testing platform) then restores offline from what is already on the machine, and nothing is written outside the
scratch directory. `dotnet new install … --debug:custom-hive DIR` does the same for templates.

**Evidence:** the SDK test restores, builds, tests and installs a local tool with no network and no change under
`~/.nuget/packages`.

**Apply:** use this for any test that consumes packages the build produces.
