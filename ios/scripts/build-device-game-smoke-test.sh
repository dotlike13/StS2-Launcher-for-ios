#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DOTNET="$ROOT/.tools/dotnet/dotnet"
GODOT="$ROOT/.tools/godot-4.5.1/Godot_mono.app/Contents/MacOS/Godot"
GAME_ROOT="${STS2_GAME_ROOT:-}"
GAME_DATA="$GAME_ROOT/SlayTheSpire2.app/Contents/Resources/data_sts2_macos_arm64"
GAME_PCK="$GAME_ROOT/SlayTheSpire2.app/Contents/Resources/Slay the Spire 2.pck"
TEAM_ID="${STS2_TEAM_ID:-}"
DEVICE_ID="${STS2_DEVICE_ID:-}"
SKIP_INSTALL="${STS2_SKIP_INSTALL:-0}"

if [[ -z "$GAME_ROOT" ]]; then
  echo "Set STS2_GAME_ROOT to the Slay the Spire 2 Steam installation." >&2
  exit 2
fi
if [[ -z "$TEAM_ID" ]]; then
  echo "Set STS2_TEAM_ID to your Apple Development team identifier." >&2
  exit 2
fi
if [[ ! "$TEAM_ID" =~ ^[A-Z0-9]{10}$ ]]; then
  echo "STS2_TEAM_ID must be a 10-character Apple Development team identifier." >&2
  exit 2
fi
BUNDLE_ID="${STS2_BUNDLE_ID:-dev.sts2apple.game.$(printf '%s' "$TEAM_ID" | tr '[:upper:]' '[:lower:]')}"
if [[ ! "$BUNDLE_ID" =~ ^[A-Za-z0-9.-]+$ ]]; then
  echo "STS2_BUNDLE_ID contains invalid characters: $BUNDLE_ID" >&2
  exit 2
fi
if [[ "$SKIP_INSTALL" != "1" && -z "$DEVICE_ID" ]]; then
  echo "Set STS2_DEVICE_ID to the connected iPhone UDID, or use STS2_SKIP_INSTALL=1." >&2
  exit 2
fi

PATCHED_DATA="$ROOT/artifacts/game-patched-data"
EXTRACTED="$ROOT/artifacts/game-pck-extracted-for-build"
OVERRIDES="$ROOT/artifacts/game-overrides"
PATCHED_PCK="$ROOT/artifacts/game-patched/SlayTheSpire2-ios-no-audio.pck"
EXPORT_DIR="$ROOT/artifacts/game-ios"
EXPORT_PROJECTS="$ROOT/artifacts/game-export-projects"
GAME_EXPORT_PROJECT="$EXPORT_PROJECTS/godot-ios-game"
DERIVED_DATA="${STS2_DERIVED_DATA:-$ROOT/artifacts/game-device-derived}"
APP="$DERIVED_DATA/Build/Products/Debug-iphoneos/Sts2Game.app"
ENTITLEMENTS="$ROOT/artifacts/game-device-entitlements.plist"
SPINE_SOURCE="$ROOT/.cache/spine-runtimes/spine-godot/bin/ios/libspine_godot.ios.template_release.framework"
SPINE_DEST="$APP/addons/spine/ios/libspine_godot.ios.template_release.framework"

for required in "$DOTNET" "$GODOT" "$GAME_DATA/sts2.dll" "$GAME_PCK" "$SPINE_SOURCE/libspine_godot.ios.template_release"; do
  if [[ ! -e "$required" ]]; then
    echo "Missing required input: $required" >&2
    exit 2
  fi
done

export DOTNET_ROOT="$ROOT/.tools/dotnet"
export PATH="$DOTNET_ROOT:$PATH"

echo "[1/7] Creating a patched dependency view without changing the Steam install..."
rm -rf "$PATCHED_DATA"
mkdir -p "$PATCHED_DATA"
while IFS= read -r -d '' file; do
  filename="$(basename "$file")"
  if [[ "$filename" != "sts2.dll" ]]; then
    ln -s "$file" "$PATCHED_DATA/$filename"
  fi
done < <(find "$GAME_DATA" -maxdepth 1 -type f -print0)
"$DOTNET" run \
  --project "$ROOT/tools/sts2-buildtime-patcher/Sts2BuildTimePatcher.csproj" \
  -c Release -- \
  "$GAME_DATA/sts2.dll" \
  "$PATCHED_DATA/sts2.dll"

echo "[2/7] Preparing the no-audio iOS PCK overrides..."
rm -rf "$EXTRACTED" "$OVERRIDES"
mkdir -p "$EXTRACTED" "$OVERRIDES/scenes" "$ROOT/artifacts/empty-godot-root"
ditto "$ROOT/overrides/ios-no-audio" "$OVERRIDES"
"$GODOT" --headless --path "$ROOT/artifacts/empty-godot-root" \
  --script "$ROOT/scripts/extract-pck-files.gd" -- \
  "$GAME_PCK" "$EXTRACTED" \
  res://scenes/game.tscn \
  res://project.binary

assembly_name_count="$(LC_ALL=C rg -ao 'sts2' "$EXTRACTED/project.binary" | wc -l | tr -d ' ')"
if [[ "$assembly_name_count" != "1" ]]; then
  echo "Expected exactly one sts2 assembly name in project.binary, found $assembly_name_count" >&2
  exit 3
fi
cp "$EXTRACTED/project.binary" "$OVERRIDES/project.binary"
LC_ALL=C perl -0pi -e 's/sts2/aot2/' "$OVERRIDES/project.binary"
if ! LC_ALL=C rg -a -q 'aot2' "$OVERRIDES/project.binary"; then
  echo "Failed to patch the NativeAOT assembly name in project.binary" >&2
  exit 3
fi

bank_loader_count="$(rg -c '^\[node name="FmodBankLoader" type="FmodBankLoader" parent="\."\]$' "$EXTRACTED/scenes/game.tscn")"
listener_count="$(rg -c '^\[node name="FmodListener2D" type="FmodListener2D" parent="AudioManager"\]$' "$EXTRACTED/scenes/game.tscn")"
if [[ "$bank_loader_count" != "1" || "$listener_count" != "1" ]]; then
  echo "Unexpected FMOD node layout in scenes/game.tscn" >&2
  exit 3
fi

awk '
  NR == 1 {
    if (!match($0, /load_steps=[0-9]+/)) {
      print "Missing game.tscn load_steps" > "/dev/stderr"
      exit 7
    }
    load_steps = substr($0, RSTART + 11, RLENGTH - 11)
    sub(/load_steps=[0-9]+/, "load_steps=" (load_steps + 1))
  }
  !launcher_resource_added && /^\[sub_resource/ {
    print "[ext_resource type=\"Script\" path=\"res://Sts2AppleLauncherNode.cs\" id=\"31_sts2apple\"]"
    print ""
    launcher_resource_added = 1
  }
  /^\[node name="FmodBankLoader" type="FmodBankLoader" parent="\."\]$/ { skip_bank_paths = 1; next }
  skip_bank_paths && /^bank_paths = / { skip_bank_paths = 0; next }
  /^\[node name="FmodListener2D" type="FmodListener2D" parent="AudioManager"\]$/ { next }
  { print }
  END {
    print ""
    print "[node name=\"Sts2AppleLauncher\" type=\"Control\" parent=\".\"]"
    print "layout_mode = 1"
    print "anchors_preset = 15"
    print "anchor_right = 1.0"
    print "anchor_bottom = 1.0"
    print "grow_horizontal = 2"
    print "grow_vertical = 2"
    print "mouse_filter = 0"
    print "script = ExtResource(\"31_sts2apple\")"
  }
' "$EXTRACTED/scenes/game.tscn" > "$OVERRIDES/scenes/game.tscn"
if rg -q 'type="Fmod' "$OVERRIDES/scenes/game.tscn"; then
  echo "FMOD nodes remain in the patched main scene" >&2
  exit 3
fi
if [[ "$(rg -c 'Sts2AppleLauncher' "$OVERRIDES/scenes/game.tscn")" -lt 2 ]]; then
  echo "The iOS launcher node was not added to scenes/game.tscn" >&2
  exit 3
fi
cp "$ROOT/probes/godot-ios-game/Sts2AppleLauncherNode.cs" "$OVERRIDES/Sts2AppleLauncherNode.cs"

echo "[3/7] Repacking the user's game PCK with local iOS overrides..."
mkdir -p "$(dirname "$PATCHED_PCK")" "$ROOT/artifacts/empty-godot-root"
rm -f "$PATCHED_PCK"
"$GODOT" --headless --path "$ROOT/artifacts/empty-godot-root" \
  --script "$ROOT/scripts/repack-pck.gd" -- \
  "$GAME_PCK" "$PATCHED_PCK" "$OVERRIDES" \
  res://addons/fmod/FmodManager.gd.remap \
  res://addons/fmod/FmodManager.gdc \
  res://addons/sentry/SentryInit.gd.remap \
  res://addons/sentry/SentryInit.gdc \
  res://src/gdscript/audio_manager_proxy.gd.remap \
  res://src/gdscript/audio_manager_proxy.gdc

echo "[4/7] Exporting the patched game assembly as an iOS NativeAOT Xcode project..."
rm -rf "$EXPORT_DIR" "$EXPORT_PROJECTS"
mkdir -p "$EXPORT_DIR"

# Godot requires a team identifier before it will generate the Xcode project.
# Keep personal signing metadata out of the tracked export preset by preparing
# an ignored, disposable project copy for this build.
mkdir -p "$GAME_EXPORT_PROJECT" "$EXPORT_PROJECTS/godot-ios-runtime"
rsync -a --delete --exclude '.godot/' \
  "$ROOT/probes/godot-ios-game/" "$GAME_EXPORT_PROJECT/"
rsync -a --delete --exclude '.godot/' \
  "$ROOT/probes/godot-ios-runtime/" "$EXPORT_PROJECTS/godot-ios-runtime/"
STS2_TEAM_ID="$TEAM_ID" perl -0pi -e \
  's#application/app_store_team_id=""#application/app_store_team_id="$ENV{STS2_TEAM_ID}"#' \
  "$GAME_EXPORT_PROJECT/export_presets.cfg"
STS2_BUNDLE_ID="$BUNDLE_ID" perl -0pi -e \
  's#application/bundle_identifier="[^"]+"#application/bundle_identifier="$ENV{STS2_BUNDLE_ID}"#' \
  "$GAME_EXPORT_PROJECT/export_presets.cfg"
if ! rg -q "application/app_store_team_id=\"$TEAM_ID\"" \
  "$GAME_EXPORT_PROJECT/export_presets.cfg"; then
  echo "Failed to configure the temporary Godot export project with STS2_TEAM_ID" >&2
  exit 3
fi
if ! rg -q "application/bundle_identifier=\"$BUNDLE_ID\"" \
  "$GAME_EXPORT_PROJECT/export_presets.cfg"; then
  echo "Failed to configure the temporary Godot export project with STS2_BUNDLE_ID" >&2
  exit 3
fi

set +e
STS2_DATA_DIR="$PATCHED_DATA" \
STS2_PATCHER_ROOT="$ROOT/tools/sts2-buildtime-patcher" \
  "$GODOT" --headless \
  --path "$GAME_EXPORT_PROJECT" \
  --export-release iOS "$EXPORT_DIR/Sts2Game"
godot_export_status=$?
set -e

# Godot 4.5.1 creates the complete Xcode/AOT output before trying an automatic
# Release archive. Personal teams use Apple Development, while that archive
# forces Apple Distribution and fails. The following manual Debug build is the
# intended path, so accept only that final archive failure.
if [[ ! -d "$EXPORT_DIR/Sts2Game.xcodeproj" ]] \
  || ! find "$EXPORT_DIR/Sts2Game/dylibs" -type d -name 'aot2_aot.xcframework' -print -quit | grep -q .; then
  echo "Godot did not produce the expected Xcode NativeAOT output (status=$godot_export_status)" >&2
  exit 4
fi
if [[ "$godot_export_status" != "0" ]]; then
  echo "Continuing after the expected automatic Release archive signing failure."
fi

# Godot always compiles dummy.cpp into the app target. Replace it with the
# Keychain C ABI bridge used by the NativeAOT launcher before Xcode builds.
cp "$ROOT/native/ios/dummy.cpp" "$EXPORT_DIR/Sts2Game/dummy.cpp"

# Finder/File Provider metadata on generated bundles causes codesign to reject
# the app with "resource fork, Finder information, or similar detritus".
xattr -cr "$EXPORT_DIR"

echo "[5/7] Building with the personal development team..."
rm -rf "$DERIVED_DATA"
if [[ "$SKIP_INSTALL" == "1" ]]; then
  XCODE_DESTINATION="generic/platform=iOS"
else
  XCODE_DESTINATION="id=$DEVICE_ID"
fi
xcodebuild \
  -project "$EXPORT_DIR/Sts2Game.xcodeproj" \
  -scheme Sts2Game \
  -configuration Debug \
  -destination "$XCODE_DESTINATION" \
  -derivedDataPath "$DERIVED_DATA" \
  -allowProvisioningUpdates \
  -allowProvisioningDeviceRegistration \
  DEVELOPMENT_TEAM="$TEAM_ID" \
  PRODUCT_BUNDLE_IDENTIFIER="$BUNDLE_ID" \
  CODE_SIGN_STYLE=Automatic \
  CODE_SIGN_IDENTITY="Apple Development" \
  IPHONEOS_DEPLOYMENT_TARGET=13.0 \
  'OTHER_LDFLAGS=$(inherited) -framework Security -Wl,-u,_sts2_apple_keychain_set -Wl,-u,_sts2_apple_keychain_get -Wl,-u,_sts2_apple_keychain_delete' \
  build

if [[ ! -d "$APP" ]]; then
  echo "Expected app was not produced: $APP" >&2
  exit 4
fi

# SteamCredentialStore resolves its private P/Invoke library against the main
# program handle. Fail the build before installation if Xcode ever stops
# exporting one of the bridge entry points from that executable.
APP_EXPORTS="$(xcrun dyld_info -exports "$APP/Sts2Game")"
for symbol in \
  _sts2_apple_keychain_set \
  _sts2_apple_keychain_get \
  _sts2_apple_keychain_delete; do
  if ! rg -q "${symbol}$" <<< "$APP_EXPORTS"; then
    echo "Missing Keychain bridge export in the iOS executable: $symbol" >&2
    exit 4
  fi
done

echo "[6/7] Installing the rebuilt game PCK and Spine iOS framework..."
APP_PCK="$(find "$APP" -maxdepth 1 -type f -name '*.pck' -print -quit)"
if [[ -z "$APP_PCK" ]]; then
  echo "The Xcode app contains no PCK" >&2
  exit 4
fi
cp -c "$PATCHED_PCK" "$APP_PCK"
mkdir -p "$(dirname "$SPINE_DEST")"
ditto "$SPINE_SOURCE" "$SPINE_DEST"

SIGNING_IDENTITY="$(security find-identity -v -p codesigning | awk '/Apple Development/ { print $2; exit }')"
if [[ -z "$SIGNING_IDENTITY" ]]; then
  echo "No Apple Development signing identity is available" >&2
  exit 5
fi
codesign -d --entitlements :- "$APP" > "$ENTITLEMENTS" 2>/dev/null
xattr -cr "$APP"
codesign --force --sign "$SIGNING_IDENTITY" --timestamp=none "$SPINE_DEST"
codesign --force --sign "$SIGNING_IDENTITY" --entitlements "$ENTITLEMENTS" --timestamp=none "$APP"
codesign --verify --deep --strict --verbose=2 "$APP"

echo "[7/7] Installing on the connected iPhone..."
if [[ "$SKIP_INSTALL" == "1" ]]; then
  echo "Skipping device installation because STS2_SKIP_INSTALL=1."
else
  xcrun devicectl device install app --device "$DEVICE_ID" "$APP"
fi

echo "app=$APP"
echo "bundle_id=$BUNDLE_ID"
echo "pck=$PATCHED_PCK"
