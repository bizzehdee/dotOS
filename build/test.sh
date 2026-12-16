#!/usr/bin/env bash
# Builds every architecture, then runs the integration tests against the build output.
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

"$dk_repo_root/build/build.sh" --arch all
dotnet test --project "$dk_repo_root/tests/Integration/DotKernel.Tests.Integration.csproj" "$@"
