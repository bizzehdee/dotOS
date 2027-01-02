#!/usr/bin/env bash
# Builds every architecture, then runs the host unit tests, the analyzer tests and the integration tests against the build
# output. Extra arguments go to both test runs.
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
. "$dk_repo_root/build/lib/host.sh"

"$dk_repo_root/build/build.sh" --arch all
dotnet test --project "$dk_repo_root/tests/Host/DotOS.Tests.Host.csproj" "$@"
dotnet test --project "$dk_repo_root/tests/Analyzers/DotOS.Tests.Analyzers.csproj" "$@"
dotnet test --project "$dk_repo_root/tests/Integration/DotOS.Tests.Integration.csproj" "$@"
