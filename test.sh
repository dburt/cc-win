#!/usr/bin/env bash
# Runs the tests with the Windows .NET SDK. As with build.sh, the output must land on a Windows drive.
set -euo pipefail

DISTRO="${WSL_DISTRO_NAME:-Ubuntu}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TESTS_UNC="\\\\wsl.localhost\\${DISTRO}$(printf '%s' "$HERE" | tr '/' '\\')\\tests\\ClaudeSessions.Tests.csproj"

powershell.exe -NoProfile -Command "
  dotnet test '$TESTS_UNC' -o (Join-Path \$env:LOCALAPPDATA 'ClaudeSessions-tests') --nologo -v minimal
  exit \$LASTEXITCODE
"
