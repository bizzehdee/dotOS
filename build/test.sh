#!/usr/bin/env bash
# Builds every architecture (riscv64: the runtime helper probe only), then runs the host unit tests and the integration tests against the build
# output. Extra arguments go to both test runs.
set -euo pipefail

dk_repo_root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

"$dk_repo_root/build/build.sh" --arch all
# riscv64 is not in "all" until it boots (plan M0-RV); its probe object is tested meanwhile.
"$dk_repo_root/build/build.sh" --arch riscv64
dotnet test --project "$dk_repo_root/tests/Host/DotKernel.Tests.Host.csproj" "$@"
dotnet test --project "$dk_repo_root/tests/Integration/DotKernel.Tests.Integration.csproj" "$@"
