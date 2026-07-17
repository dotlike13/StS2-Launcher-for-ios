# sts2-apple

Technical feasibility probes for running a legally owned copy of Slay the
Spire 2 on a personally signed iPhone build.

This repository never vendors or redistributes game files. Probes read the
local Steam installation through `STS2_DATA_DIR`.

## Current personal-device build

The current build starts with an in-game iPhone launcher. It can:

- sign in to Steam with password, Steam Guard code, or mobile confirmation;
- retain only the persistent Steam refresh session in iOS Keychain (the
  password is never stored);
- download Steam Cloud saves into the iOS save root before game
  initialization;
- upload the current iOS saves to Steam Cloud; and
- start the game without Steam or network access.

The game runtime, local saves, and menu flow have been exercised on a physical
iPhone. SteamKit authentication succeeds in a separate local desktop-side
protocol probe, but the current iOS NativeAOT build can still stall during early
SteamAuth initialization before a mobile confirmation is sent. Treat Steam
login and Cloud transfer as experimental until that device issue is resolved.

Cloud transfer is always manual and requires pressing the selected action a
second time within 15 seconds. A download backs up overwritten iPhone files.
An upload first downloads and backs up every Steam file it will overwrite.
The upload is non-destructive: it does not delete other Steam Cloud files.

Build and install on the configured iPhone:

```bash
STS2_GAME_ROOT="/path/to/Steam/steamapps/common/Slay the Spire 2" \
STS2_TEAM_ID="YOUR_APPLE_TEAM_ID" \
STS2_DEVICE_ID="YOUR_IPHONE_UDID" \
  scripts/build-device-game-smoke-test.sh
```

Build and sign without installing when the phone is disconnected:

```bash
STS2_GAME_ROOT="/path/to/Steam/steamapps/common/Slay the Spire 2" \
STS2_TEAM_ID="YOUR_APPLE_TEAM_ID" \
STS2_SKIP_INSTALL=1 \
  scripts/build-device-game-smoke-test.sh
```

Generated app:

```text
artifacts/game-device-derived/Build/Products/Debug-iphoneos/Sts2Game.app
```

The iOS game reads saves from `user://default/1`, which maps to the app's
`Documents/default/1` directory. Safety copies are kept under
`Documents/sts2-apple-backups`. Steam Cloud's paths such as `settings.save`
and `profile1/saves/progress.save` are mapped relative to that root.

This remains a personal technical port: game files are copied only from the
user's local Steam installation and are never committed. Audio builds use the
official `fmod-gdextension` 6.1.0-4.5.0 iOS release that matches the descriptor
in the game PCK. The build downloads that release into the ignored local cache,
verifies its SHA-256 digest, and lets Godot embed and sign its FMOD framework.
No FMOD or game binary is committed to this repository.

For a repeatable offline build, download the matching `addons.zip` once and
point the build at it:

```bash
STS2_FMOD_ADDONS_ZIP=/absolute/path/to/addons.zip \
STS2_GAME_ROOT="/path/to/Steam/steamapps/common/Slay the Spire 2" \
STS2_TEAM_ID="YOUR_APPLE_TEAM_ID" \
STS2_SKIP_INSTALL=1 \
  scripts/build-device-game-smoke-test.sh
```

Never commit Steam credentials, refresh tokens, provisioning profiles, signing
keys, generated apps, game assemblies, PCK files, saves, device logs, or local
build artifacts. The repository ignore rules cover the expected local paths,
but review the staged file list before every public push.

See [third-party notices](THIRD_PARTY_NOTICES.md) before any redistribution.

## Probe commands

Run the empty iOS Native AOT baseline, the rooted game-assembly probe, and the
Godot iOS runtime probe:

```bash
chmod +x scripts/run-aot-probes.sh
scripts/run-aot-probes.sh
```

Override the detected Steam path when necessary:

```bash
STS2_DATA_DIR=/absolute/path/to/data_sts2_macos_arm64 scripts/run-aot-probes.sh
```

Generated binaries and logs belong under `artifacts/` and are ignored by Git.

Compare the game's reflection-based type discovery under regular .NET and
NativeAOT:

```bash
chmod +x scripts/run-reflection-probe.sh
scripts/run-reflection-probe.sh
```

The measured results and remaining blockers are documented in
[`docs/technical-validation.md`](docs/technical-validation.md).

Prove that the essential runtime Harmony patches can be moved to build time
and still compile with iOS NativeAOT:

```bash
chmod +x scripts/run-buildtime-patch-probe.sh
scripts/run-buildtime-patch-probe.sh
```

## License

The source in this directory is provided under the parent repository's MIT
License. Adapted and dependency-specific terms are recorded in
[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). Generated apps and locally
supplied game/runtime assets are not covered by that MIT grant and must not be
redistributed without satisfying their respective licenses.
