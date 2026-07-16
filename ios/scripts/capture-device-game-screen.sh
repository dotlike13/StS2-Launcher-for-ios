#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DEVICE_ID="${STS2_DEVICE_ID:-}"
TEAM_ID="${STS2_TEAM_ID:-}"
TEST_ROOT="$ROOT/tests/device-ui"
DERIVED_DATA="$ROOT/artifacts/device-ui-derived"
RESULT_BUNDLE="$ROOT/artifacts/device-ui-test.xcresult"
ATTACHMENTS="$ROOT/artifacts/device-ui-attachments"

if [[ -z "$DEVICE_ID" || -z "$TEAM_ID" ]]; then
  echo "Set STS2_DEVICE_ID and STS2_TEAM_ID before running device UI tests." >&2
  exit 2
fi

if ! command -v xcodegen >/dev/null 2>&1; then
  echo "xcodegen is required (brew install xcodegen)." >&2
  exit 2
fi

xcodegen generate --spec "$TEST_ROOT/project.yml" --project "$TEST_ROOT"
rm -rf "$DERIVED_DATA" "$RESULT_BUNDLE" "$ATTACHMENTS"

xcodebuild \
  -project "$TEST_ROOT/Sts2DeviceUITests.xcodeproj" \
  -scheme Sts2DeviceUITests \
  -destination "id=$DEVICE_ID" \
  -derivedDataPath "$DERIVED_DATA" \
  -resultBundlePath "$RESULT_BUNDLE" \
  -allowProvisioningUpdates \
  -allowProvisioningDeviceRegistration \
  DEVELOPMENT_TEAM="$TEAM_ID" \
  test

mkdir -p "$ATTACHMENTS"
xcrun xcresulttool export attachments \
  --path "$RESULT_BUNDLE" \
  --output-path "$ATTACHMENTS"

find "$ATTACHMENTS" -type f -name '*.png' -print
