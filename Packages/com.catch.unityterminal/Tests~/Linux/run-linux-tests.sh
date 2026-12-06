#!/usr/bin/env bash
# Linux tests for the terminal's Linux code, run on Linux (or WSL) with the .NET SDK (8 or later):
#   bash Packages/com.catch.unityterminal/Tests~/Linux/run-linux-tests.sh
# They run the code with .NET, not Unity's Mono: they check the Linux system side (PTY, processes, sockets, the host
# and the Unity side's connection), not the Unity Linux editor itself.
# Build output goes to a temporary folder; nothing is written into the package. No HTTPS developer certificate,
# telemetry or first-run setup.
set -u
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# Build output: UT_TEST_OUT, else a temporary folder. The tests themselves use the system temp folder (sockets and
# permissions need a Linux file system, not a Windows drive under WSL).
out="${UT_TEST_OUT:-${TMPDIR:-/tmp}/unityterminal-linux-tests}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
status=0
for project in Pty Host Client; do
  dotnet build "$here/$project/$project.csproj" -nologo -v q --artifacts-path "$out" || { echo "Build failed: $project" >&2; exit 1; }
done
host="$(find "$out/bin/Host" -name TerminalSessionHost.dll | head -1)"
dotnet "$(find "$out/bin/Pty" -name Pty.dll | head -1)" || status=1
dotnet "$(find "$out/bin/Client" -name Client.dll | head -1)" "$host" || status=1
exit $status
