#!/usr/bin/env bash
# Linux counterpart of Build-Host.ps1: compiles the terminal host with the C# compiler and Mono class libraries that
# ship inside the Unity Editor, so no SDK install is needed. Unity runs it as: bash Build-Host.sh OUTPUT UNITY_DATA
# (UNITY_DATA = EditorApplication.applicationContentsPath). Unity's Mono (UNITY_DATA/MonoBleedingEdge/bin/mono) runs
# the result. Keep the source list in sync with the cache-key list in Editor/HostedTerminalSession.cs.
# Not run on Linux yet (written on Windows): every failure says what it looked for.
set -u
out="${1:?output path}"
data="${2:?Unity Data folder}"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
editor="$here/../Editor"
sources=(
  "$editor/ShellSession.cs" "$editor/ShellCatalog.cs" "$editor/TerminalPlatform.cs" "$editor/ConPtySession.cs"
  "$editor/UnixPtySession.cs" "$editor/TerminalScreen.cs" "$editor/TerminalBuffer.cs" "$editor/AnsiParser.cs"
  "$editor/TerminalHostProtocol.cs" "$here/TerminalSessionHost.cs"
)
dir="$(dirname "$out")"
mkdir -p "$dir" || { echo "Cannot create $dir" >&2; exit 1; }

# One build at a time per cache folder (another terminal may be building the same host).
if command -v flock >/dev/null 2>&1; then
  exec 9>"$dir/.build.lock"
  flock -w 60 9 || { echo "Terminal host build timed out waiting for another build." >&2; exit 1; }
fi
[ -f "$out" ] && exit 0

# Class libraries to compile against: the reference set if present, else Mono's 4.5 profile.
lib=""
for candidate in "$data/MonoBleedingEdge/lib/mono/4.7.1-api" "$data/MonoBleedingEdge/lib/mono/4.5"; do
  if [ -f "$candidate/mscorlib.dll" ]; then lib="$candidate"; break; fi
done
if [ -z "$lib" ]; then
  echo "No Mono class libraries found (looked for mscorlib.dll in $data/MonoBleedingEdge/lib/mono/4.7.1-api and .../4.5)." >&2
  exit 1
fi

tmp="$dir/host-$$.exe"
args=(-nologo -noconfig -nostdlib+ -target:exe -optimize+ -define:UNITYTERMINAL_LINUX "-out:$tmp"
  "-r:$lib/mscorlib.dll" "-r:$lib/System.dll" "-r:$lib/System.Core.dll" "-r:$lib/System.IO.Compression.dll"
  "${sources[@]}")

# Compiler: Unity's Roslyn on its .NET runtime, else the csc.exe that ships with its Mono.
if [ -x "$data/NetCoreRuntime/dotnet" ] && [ -f "$data/DotNetSdkRoslyn/csc.dll" ]; then
  "$data/NetCoreRuntime/dotnet" exec "$data/DotNetSdkRoslyn/csc.dll" "${args[@]}"
elif [ -x "$data/MonoBleedingEdge/bin/mono" ] && [ -f "$data/MonoBleedingEdge/lib/mono/4.5/csc.exe" ]; then
  "$data/MonoBleedingEdge/bin/mono" "$data/MonoBleedingEdge/lib/mono/4.5/csc.exe" "${args[@]}"
else
  echo "No C# compiler found. Looked for $data/NetCoreRuntime/dotnet with $data/DotNetSdkRoslyn/csc.dll," \
    "and $data/MonoBleedingEdge/bin/mono with $data/MonoBleedingEdge/lib/mono/4.5/csc.exe." >&2
  exit 1
fi
status=$?
if [ $status -ne 0 ] || [ ! -f "$tmp" ]; then
  rm -f "$tmp"
  echo "Terminal host compile failed (exit $status, class libraries $lib)." >&2
  exit 1
fi
mv -f "$tmp" "$out"
