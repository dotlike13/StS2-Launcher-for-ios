#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOTNET="$ROOT/.tools/dotnet/dotnet"
ARTIFACTS="$ROOT/artifacts/reflection/aot"

if [[ ! -x "$DOTNET" ]]; then
  echo "Missing local .NET SDK at $DOTNET" >&2
  exit 2
fi

if [[ -z "${STS2_DATA_DIR:-}" ]]; then
  echo "Set STS2_DATA_DIR to the game's data_sts2_macos_arm64 directory." >&2
  exit 2
fi
export STS2_DATA_DIR

echo "[1/3] Running the reflection census under the regular .NET runtime..."
"$DOTNET" run \
  --project "$ROOT/probes/sts2-reflection/Sts2ReflectionProbe.csproj" \
  -c Release

rm -rf "$ARTIFACTS"

echo "[2/3] Publishing the same census with macOS ARM64 NativeAOT..."
"$DOTNET" publish \
  "$ROOT/probes/sts2-reflection/Sts2ReflectionProbe.csproj" \
  -c Release \
  -r osx-arm64 \
  -o "$ARTIFACTS" \
  --nologo

echo "[3/3] Running the NativeAOT executable..."
"$ARTIFACTS/Sts2ReflectionProbe"
