#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOTNET="$ROOT/.tools/dotnet/dotnet"
ARTIFACTS="$ROOT/artifacts/aot"

if [[ ! -x "$DOTNET" ]]; then
  echo "Missing local .NET SDK at $DOTNET" >&2
  exit 2
fi

if [[ -z "${STS2_DATA_DIR:-}" ]]; then
  echo "Set STS2_DATA_DIR to the game's data_sts2_macos_arm64 directory." >&2
  exit 2
fi
export STS2_DATA_DIR

rm -rf "$ARTIFACTS"
mkdir -p "$ARTIFACTS/baseline" "$ARTIFACTS/sts2" "$ARTIFACTS/godot-runtime"

echo "[1/3] Publishing the minimal iOS ARM64 Native AOT static library..."
"$DOTNET" publish \
  "$ROOT/probes/native-aot-baseline/NativeAotBaseline.csproj" \
  -c Release \
  -r ios-arm64 \
  -o "$ARTIFACTS/baseline" \
  --nologo

echo "[2/3] Publishing the same probe with sts2.dll rooted..."
"$DOTNET" publish \
  "$ROOT/probes/sts2-aot/Sts2AotProbe.csproj" \
  -c Release \
  -r ios-arm64 \
  -o "$ARTIFACTS/sts2" \
  --nologo

echo "[3/3] Publishing the Godot 4.5.1 iOS Native AOT runtime..."
"$DOTNET" publish \
  "$ROOT/probes/godot-ios-runtime/Sts2AppleRuntime.csproj" \
  -c ExportRelease \
  -r ios-arm64 \
  -o "$ARTIFACTS/godot-runtime" \
  --nologo

echo "Native AOT probes completed."
