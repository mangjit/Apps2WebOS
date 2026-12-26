# Apps2WebOS

A **.NET 10 MAUI** Android app for installing, patching, managing, and controlling apps on **LG webOS Smart TVs** — modeled after the modular architecture of `Apps2Samsung`, adapted end-to-end for LG webOS.

## Features
- **Zero-CLI In-Process SSH & Luna Engine (`Apps2WebOS.Core`)**:
  - Pairs with **LG Developer Mode** (`http://<TV_IP>:9991/webos_rsa` + 6-char passphrase → SSH on port `9922` as `prisoner`) or **Rooted / Homebrew Channel SSH** (port `22` as `root`).
  - Uploads `.ipk` packages over SFTP and invokes `luna://com.webos.appInstallService/dev/install`, `/dev/remove`, `applicationManager/dev/listApps`, and `/launch`.
  - **1-Tap Dev Mode Timer Renewal** via LG's `ResetDevModeSession.dev` endpoint using `/var/luna/preferences/devmode_enabled`.
- **Pure-C# `.ipk` Packager & Patcher Pipeline**:
  - Built-in Unix `ar` + `tar.gz` reader/writer (no external tools or XMLDSig signing needed).
  - Supports App ID renaming, Title override, and Custom CSS/JS injection into web apps (e.g., Jellyfin tweaks).
- **Live Dual-Repo webOS App Catalog (200+ Apps)**:
  - Combines `https://repo.webosbrew.org/api/apps.json` (77 apps) and `https://tolgakurtuluss.github.io/awesome-webos/apps.json` (127 additional non-duplicate apps) with category filters, No-Root Dev Mode filter, Native/Web/Variant badges, SHA-256 verification, and pre-install conflict guards (e.g., YouTube AdFree vs official YouTube).
  - Supports adding custom Homebrew repo `apps.json` URLs, custom GitHub Releases `.ipk` repos, and local `.ipk` files from Android storage.
- **LG SSAP Remote Control & Magic Remote Touchpad**:
  - Connects over `wss://<TV_IP>:3001` / `ws://<TV_IP>:3000` with persistent `client-key` pairing, Magic Remote cursor touchpad (drag + tap-to-click), D-Pad/media keys, live IME text input, volume/power, and Wake-on-LAN.

## Building
Because `.NET 10 MAUI` Android workloads build on Linux/macOS/Windows x64/arm64 hosts (not directly inside Termux):
- Push to GitHub to trigger [build-android.yml](.github/workflows/build-android.yml) and download the compiled `.apk` artifact.
- Or build locally on a workstation with `.NET 10 SDK` + `dotnet workload install maui-android`:
  ```bash
  dotnet test tests/Apps2WebOS.Core.Tests/Apps2WebOS.Core.Tests.csproj
  dotnet publish src/Apps2WebOS.Mobile/Apps2WebOS.Mobile.csproj -f net10.0-android -c Release -p:AndroidPackageFormat=apk
  ```
