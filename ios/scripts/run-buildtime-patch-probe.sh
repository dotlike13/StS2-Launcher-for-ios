#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOTNET="$ROOT/.tools/dotnet/dotnet"
PATCHED_DATA="$ROOT/artifacts/patched-data"
OUTPUT="$ROOT/artifacts/aot/sts2-patched"

if [[ ! -x "$DOTNET" ]]; then
  echo "Missing local .NET SDK at $DOTNET" >&2
  exit 2
fi

if [[ -z "${STS2_DATA_DIR:-}" ]]; then
  echo "Set STS2_DATA_DIR to the game's data_sts2_macos_arm64 directory." >&2
  exit 2
fi
export STS2_DATA_DIR
if [[ ! -f "$STS2_DATA_DIR/sts2.dll" ]]; then
  echo "Missing game assembly at $STS2_DATA_DIR/sts2.dll" >&2
  exit 2
fi

rm -rf "$PATCHED_DATA" "$OUTPUT"
mkdir -p "$PATCHED_DATA"

while IFS= read -r -d '' file; do
  filename="$(basename "$file")"
  if [[ "$filename" != "sts2.dll" ]]; then
    ln -s "$file" "$PATCHED_DATA/$filename"
  fi
done < <(find "$STS2_DATA_DIR" -maxdepth 1 -type f -print0)

echo "[1/2] Rewriting desktop-only platform entry points..."
"$DOTNET" run \
  --project "$ROOT/tools/sts2-buildtime-patcher/Sts2BuildTimePatcher.csproj" \
  -c Release \
  -- \
  "$STS2_DATA_DIR/sts2.dll" \
  "$PATCHED_DATA/sts2.dll"

echo "[2/2] Publishing the rewritten assembly as an iOS ARM64 NativeAOT library..."
STS2_DATA_DIR="$PATCHED_DATA" "$DOTNET" publish \
  "$ROOT/probes/sts2-aot/Sts2AotProbe.csproj" \
  -c Release \
  -r ios-arm64 \
  -o "$OUTPUT" \
  --nologo

echo "Build-time patch probe completed."
