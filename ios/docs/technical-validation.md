# iPhone technical validation

Validated on 2026-07-17 with an Apple Silicon Mac, Xcode 26.2, Godot
4.5.1-stable Mono, .NET SDK 9.0.316, and the locally installed Steam macOS
build of Slay the Spire 2. No game file is stored in this repository.

## Verdict

The core port is technically possible and the personally signed build now
boots into the game, starts runs, enters combat, saves progress, and returns
to the main menu. The iOS build now packages the matching FMOD adapter, core,
and Studio libraries and preserves the game's original FMOD nodes and bank
list. Physical-device audio playback still needs a final listening test.

The important distinction from `Ekyso/StS2-Launcher` is the managed runtime:
Android can load the desktop assemblies into CoreCLR and apply Harmony patches
at runtime. iOS cannot rely on that JIT/reflection-emit path. The corresponding
iOS design is:

1. copy files from the user's legally owned local installation;
2. rewrite the required game methods before compilation;
3. compile the game and wrapper assemblies with .NET NativeAOT;
4. register the original `sts2` assembly with Godot's C# script bridge;
5. package iOS builds of the native GDExtensions; and
6. sign the generated Xcode application with the user's personal team.

## Results obtained

| Probe | Result | Evidence |
| --- | --- | --- |
| Empty .NET NativeAOT static library, `ios-arm64` | PASS | 2.6 MB archive |
| `sts2.dll` fully rooted in an iOS NativeAOT build | PASS | 338 MB archive |
| Godot 4.5.1 C# runtime plus fully rooted `sts2.dll` | PASS | 73 MB iOS ARM64 dylib |
| Godot native entry point | PASS | `_godotsharp_game_main_init` is exported |
| iOS Mach-O metadata | PASS | platform iOS, minimum 12.2, SDK 26.2 |
| Godot iOS export and unsigned device link | PASS | 158 MB ARM64 `.app` produced with engine and AOT framework |
| Reflection parity under NativeAOT | PASS | JIT and AOT both found 9,408 types and 1,624 concrete model types |
| Build-time platform patch followed by iOS AOT | PASS | Steam, telemetry, and Sentry entry methods rewritten; complete dependency set compiled |
| Spine 4.2 GDExtension cross-compile | PASS | 1.2 MB iOS ARM64 framework, minimum iOS 12.0 |
| FMOD 2.03.06 Godot GDExtension packaging | PASS | Matching iOS ARM64 framework and core/Studio archives embedded through Godot's Xcode export, signed by Xcode, and accepted by strict deep code-sign verification |
| Personal-team signing and physical-device install | PASS | installed on an iPhone 15 Plus running iOS 26.5 |
| Physical-device Godot/.NET NativeAOT launch | PASS | graphics context, Godot workers/audio, and the `Sts2AppleRuntime` .NET finalizer thread were live without a crash |
| SteamKit2 3.4.0 in iOS NativeAOT | PARTIAL | device, simulator-arm64, and simulator-x64 AOT publications generated one XCFramework; physical-device authentication currently stalls during early SteamAuth initialization |
| iOS Keychain bridge | PASS | `Security.framework` linked and all three C ABI symbols retained in the signed ARM64 executable |
| Launcher save-path mapping | PASS | Steam root paths map to the verified iOS `Documents/default/1` save root before game initialization |

The stock Godot source generator registers only the wrapper assembly. The
probe supplies its own `godotsharp_game_main_init` and calls
`ScriptManagerBridge.LookupScriptsInAssembly` for both `sts2.dll` and the
wrapper. This is necessary because the original PCK refers to C# scripts in
the game assembly.

The probe uses iOS 13.0 as its deployment floor because the bundled Godot
MoltenVK archive is built for iOS 13.0. The managed AOT framework itself has a
12.2 floor.

The full game AOT analysis reports 317 linker/AOT diagnostic occurrences.
Most originate in Harmony/MonoMod or reflection-heavy paths. The three
game-code `IL3050` warnings are in save migration, mod manifest JSON handling,
and atlas JSON deserialization. They do not prevent compilation, but each
must be exercised in a device smoke-test before the build can be considered
reliable.

## Native extension findings

The 1.8 GB game PCK contains `.gdextension` manifests with iOS entries, but the
macOS Steam package does not contain the referenced iOS binaries.

| Extension | PCK iOS declaration | Current status |
| --- | --- | --- |
| FMOD Godot | iOS XCFramework plus `libfmod*_iphoneos.a` | Matching 6.1.0-4.5.0 release is downloaded, hash-checked, embedded, linked, and signed locally |
| Spine Godot | iOS release/debug frameworks | Rebuilt successfully from the official Spine 4.2 runtime source |
| Sentry Godot | none | Must be disabled or replaced; personal builds should disable it |
| Steamworks | desktop native library | Game platform initialization must be bypassed; local-only saves can work without Steam |

The FMOD and Spine outputs must not be committed or redistributed without
complying with their licenses. The game PCK, DLLs, and assets must likewise
remain local.

## Remaining work

1. Complete a physical-iPhone listening test through the title screen and a
   combat encounter, then test interruption and route changes with silent mode,
   headphones, Bluetooth, and app backgrounding.
2. Finish physical-iPhone Steam login diagnostics. The same SteamKit credential,
   mobile-confirmation, refresh-session, and ownership flow succeeds in a local
   desktop probe, while the iOS NativeAOT launcher currently stalls before its
   first connection progress log. Then exercise download, upload, and Keychain
   retention on the device.
3. Test suspend/resume and memory pressure during longer runs.
4. Add version/hash guards. A Steam update can invalidate patched method
   signatures or require the AOT preservation list to change.

## Practical scope recommendation

Keep Steam Cloud actions explicit and manual for this personal build. Automatic
sync on lifecycle events would make partial uploads and save conflicts harder
to recover from on a high-memory experimental port.

## Primary references

- [Ekyso/StS2-Launcher](https://github.com/Ekyso/StS2-Launcher)
- [Godot 4.5 iOS export documentation](https://docs.godotengine.org/en/4.5/tutorials/export/exporting_for_ios.html)
- [Godot 4.5 iOS plugin documentation](https://docs.godotengine.org/en/4.5/tutorials/platform/ios/ios_plugin.html)
- [.NET NativeAOT frameworks for iOS-like platforms](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/ios-like-platforms/creating-and-consuming-custom-frameworks)
- [FMOD Godot GDExtension source](https://github.com/utopia-rise/fmod-gdextension)
- [Official Spine 4.2 Godot runtime source](https://github.com/EsotericSoftware/spine-runtimes/tree/4.2/spine-godot)
- [FMOD licensing](https://www.fmod.com/licensing)
