#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CACHE_ROOT="${STS2_CACHE_ROOT:-$ROOT/.cache}"
FMOD_GDEXTENSION_VERSION="6.1.0-4.5.0"
FMOD_GDEXTENSION_SHA256="8796f6cd1cb38bf7ff4da2648f8af2695244ffdb80a7ac4ab8a171ca44895713"
FMOD_GDEXTENSION_URL="https://github.com/utopia-rise/fmod-gdextension/releases/download/$FMOD_GDEXTENSION_VERSION/addons.zip"
ARCHIVE="${STS2_FMOD_ADDONS_ZIP:-$CACHE_ROOT/downloads/fmod-gdextension-$FMOD_GDEXTENSION_VERSION-addons.zip}"
OUTPUT_ROOT="$CACHE_ROOT/fmod-gdextension/$FMOD_GDEXTENSION_VERSION"
IOS_OUTPUT="$OUTPUT_ROOT/ios"

required_files=(
  "libGodotFmod.ios.template_release.xcframework/Info.plist"
  "libGodotFmod.ios.template_release.xcframework/ios-arm64/libGodotFmod.ios.template_release.universal.dylib"
  "libfmod_iphoneos.a"
  "libfmodstudio_iphoneos.a"
)

is_complete() {
  if [[ ! -f "$OUTPUT_ROOT/fmod.gdextension" ]]; then
    return 1
  fi
  local relative_path
  for relative_path in "${required_files[@]}"; do
    if [[ ! -f "$IOS_OUTPUT/$relative_path" ]]; then
      return 1
    fi
  done
}

mkdir -p "$(dirname "$ARCHIVE")" "$OUTPUT_ROOT"

if [[ ! -f "$ARCHIVE" ]]; then
  echo "Downloading FMOD GDExtension $FMOD_GDEXTENSION_VERSION..." >&2
  curl --fail --location --retry 3 --output "$ARCHIVE" "$FMOD_GDEXTENSION_URL"
fi

actual_sha256="$(shasum -a 256 "$ARCHIVE" | awk '{ print $1 }')"
if [[ "$actual_sha256" != "$FMOD_GDEXTENSION_SHA256" ]]; then
  echo "FMOD archive checksum mismatch: $ARCHIVE" >&2
  echo "expected=$FMOD_GDEXTENSION_SHA256" >&2
  echo "actual=$actual_sha256" >&2
  exit 3
fi

if ! is_complete; then
  temporary_root="$OUTPUT_ROOT/.extract.$$"
  trap 'rm -rf "$temporary_root"' EXIT
  rm -rf "$temporary_root"
  mkdir -p "$temporary_root"
  unzip -q "$ARCHIVE" \
    'fmod/fmod.gdextension' \
    'fmod/libs/iOS/libGodotFmod.ios.template_release.xcframework/*' \
    'fmod/libs/iOS/libfmod_iphoneos.a' \
    'fmod/libs/iOS/libfmodstudio_iphoneos.a' \
    -d "$temporary_root"

  rm -rf "$IOS_OUTPUT"
  mv "$temporary_root/fmod/libs/iOS" "$IOS_OUTPUT"
  mv "$temporary_root/fmod/fmod.gdextension" "$OUTPUT_ROOT/fmod.gdextension"
  rm -rf "$temporary_root"
  trap - EXIT
fi

if ! is_complete; then
  echo "The FMOD iOS release is incomplete under $IOS_OUTPUT" >&2
  exit 4
fi

fmod_dylib="$IOS_OUTPUT/libGodotFmod.ios.template_release.xcframework/ios-arm64/libGodotFmod.ios.template_release.universal.dylib"
if ! grep -q 'arm64' < <(file "$fmod_dylib"); then
  echo "The FMOD GDExtension does not contain an iOS arm64 binary" >&2
  exit 4
fi
if ! grep -q '_fmod_library_init$' < <(nm -gU "$fmod_dylib"); then
  echo "The FMOD GDExtension entry point is missing" >&2
  exit 4
fi
if ! grep -q '_load_all_fmod_plugins$' < <(nm -u "$fmod_dylib"); then
  echo "The FMOD GDExtension no longer uses the expected iOS plugin loader ABI" >&2
  exit 4
fi

printf '%s\n' "$IOS_OUTPUT"
