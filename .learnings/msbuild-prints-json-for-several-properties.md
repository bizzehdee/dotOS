# `dotnet msbuild -getProperty` prints JSON when asked for more than one property

Established: 2026-12-21

With one `-getProperty:Name`, `dotnet msbuild <project> -nologo` prints the bare value. With two or more, it prints a JSON
object, `{"Properties": {"Name": "value", ...}}`, one property a line. An empty property appears as `""`.

**Evidence:** #59. Reading an app's six manifest properties in `build.sh` with one call per program.

**Apply:** ask for every property in one call, and read each with `sed -n 's/.*"Name": "\(.*\)".*/\1/p'` (`app_property` in
`build.sh`). That avoids one msbuild start per property, about a second each.
