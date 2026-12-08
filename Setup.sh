#!/bin/sh
# f&rtbox setup for Linux and macOS (Windows: Setup.bat).
# Pass --verbose for full build output.
set -e
cd -- "$(dirname -- "$0")"

if ! command -v dotnet >/dev/null 2>&1; then
    echo "The .NET 11 SDK is required but 'dotnet' was not found on PATH."
    echo "Install it from https://dotnet.microsoft.com/download and rerun ./Setup.sh."
    exit 1
fi

exec dotnet run --verbosity quiet --project ./engine/Tools/SboxBuild/SboxBuild.csproj -- bootstrap "$@"
