# Third-party notices

## Ekyso/StS2-Launcher

The Steam authentication and Steam Cloud protocol implementation in this
repository is adapted from Ekyso/StS2-Launcher.

MIT License

Copyright (c) 2026 Eky

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

Source: https://github.com/Ekyso/StS2-Launcher

## SteamKit2

SteamKit2 is used as the unmodified NuGet package, version 3.4.0. It is
licensed under LGPL-2.1 and maintained by the SteamRE Team.

Source and license: https://github.com/SteamRE/SteamKit

SteamKit2 brings unmodified NuGet dependencies including protobuf-net
(Apache-2.0), ZstdSharp.Port (MIT), and System.IO.Hashing (MIT). Their source
and license metadata are available from their NuGet package pages and upstream
repositories. No package binary is committed here.

Because an iOS NativeAOT build may statically compile managed dependencies into
the application, anyone redistributing a generated app is responsible for
satisfying SteamKit2's LGPL-2.1-only requirements, including the applicable
source and relinking obligations. This repository is intended for personal
builds and does not distribute a generated app.

## Mono.Cecil

The build-time assembly rewriter references the unmodified Mono.Cecil 0.11.6
NuGet package, licensed under the MIT License.

Source and license: https://github.com/jbevain/cecil

## FMOD and fmod-gdextension

The personal iOS build downloads the unmodified `fmod-gdextension`
6.1.0-4.5.0 release at build time. The adapter source is MIT licensed and the
release includes FMOD Engine binaries governed by Firelight Technologies'
separate FMOD license. No downloaded FMOD binary is committed to this
repository.

Adapter source and release: https://github.com/utopia-rise/fmod-gdextension

FMOD licensing: https://www.fmod.com/licensing

Anyone building or redistributing an application is responsible for confirming
that their use and distribution of FMOD complies with the applicable license.

## Godot Engine and other runtime components

Godot Engine is MIT licensed. The locally built Spine runtime and the user's
Slay the Spire 2 files have their own licenses and are intentionally excluded
from this repository. Do not redistribute the generated app or those assets
without separately satisfying all applicable licenses.
