#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
: "${VINTAGE_STORY:?Set VINTAGE_STORY to the extracted game or server directory}"
export VINTAGE_STORY="$(cd "$VINTAGE_STORY" && pwd)"
python3 build/check_docs.py
dotnet restore ArcanumLib.slnx --locked-mode
dotnet build ArcanumLib.slnx --no-restore -c Release -warnaserror -p:CreateReleasePackages=true
version=$(python3 -c 'import json; print(json.load(open("resources/modinfo.json"))["version"])')
zip="ArcanumLib-$version.zip"
(cd artifacts && sha256sum -c "$zip.sha256")
unzip -oq "artifacts/$zip" ArcanumLib.dll -d artifacts/sdk
# The deterministic ZIP timestamp can leave MSBuild and Roslyn using a cached reference.
touch artifacts/sdk/ArcanumLib.dll
dotnet restore tests/Consumer --locked-mode
dotnet build tests/Consumer -c Release --no-restore -warnaserror
dotnet test tests/ArcanumLib.Tests -c Release --no-build
python3 build/smoke.py
dotnet test tests/ArcanumLib.AtlasTests -c Release --no-build
