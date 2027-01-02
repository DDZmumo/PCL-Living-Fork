#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet test ../../tests/Avalonia/Backend/PCLLF.Avalonia.Backend.Tests.csproj -c Release
python3 package.py --rid linux-x64
