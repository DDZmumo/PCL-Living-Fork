#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet test Tests/PCLLF.Linux.Tests.csproj -c Release
python3 package.py --rid linux-x64
