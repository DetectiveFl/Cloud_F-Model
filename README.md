# Cloud FModel

Cloud FModel is a personal Windows build of [FModel](https://github.com/4sval/FModel) for browsing Unreal Engine game assets directly from Steam depots. It currently includes defaults for The Outlast Trials (App 1304930, Depot 1304931).

## What it does

- Reads Steam depot manifests and mounts every Unreal `.pak` and `.utoc` archive into an in-memory virtual file system.
- Builds the asset tree from archive indexes. Payload chunks are requested from Steam CDN when an asset is opened, exported, or compared. It can also expose loose content files such as video assets.
- Supports current manifest polling, pinned historical manifest IDs, Steam PICS latest lookup, editable manifest presets, Steam Guard and QR login, and encrypted per-user refresh-token storage.
- Exports raw package data, parsed properties and supported previews through FModel. It creates `.fbkp` snapshots and can compare snapshots or use them to filter new and modified entries.

By using this, you can access assets from different versions or games without downloading them to your computer.

## Run the release

Download `CloudFModel.7z` from the GitHub Releases page, extract it, then run `FModel.exe --steam` (or use the included shortcut). Requires Windows x64 and .NET 10 Desktop Runtime. On first sign-in, scan the QR with the Steam mobile app or use the username/password form. The Steam account must have access to the depot. You may instead import a TotFastGrabber `steam_token.json` through the login dialog. The token remains local and is protected with Windows DPAPI for the current Windows user.

## Select a manifest

Use **Steam → Manifest**. The blank `Парсинг` choice checks the live public branch every three seconds. Choose a preset or enter a manifest ID to pin that version. `Fetch Latest` asks Steam PICS for the current ID. The initial preset list is in `FModel/steam_manifests.json`; the editable user copy is `%LOCALAPPDATA%\FModel\Steam\steam_manifests.json`.

The manifest is supplied by the user or Steam. Access to older manifests depends on Steam account and depot permissions. AES keys and user tokens are not shipped in source or release archives. Enter your AES key in Manifest settings. Refresh tokens and application settings are stored outside the repository under the user's local AppData.

## Build from source

```powershell
dotnet build FModel/FModel.csproj
```

This repository includes FModel changes, the CUE4Parse and Snooper source submodules, and a small `SteamTests` project. To skip the CUE4Parse native CMake build when compiling, use `-p:CUE4PARSE_SKIP_NATIVE=true`. The release package contains the matching CUE4Parse native runtime DLL.

## Credits and license

Cloud integration is maintained as a personal fork. FModel, CUE4Parse, Snooper and their dependencies retain their respective licenses and notices. See `LICENSE`, `NOTICE`, and the upstream repositories for license details. This project is not affiliated with or endorsed by Valve or Red Barrels.

## Required upstream source folders

The `CUE4Parse` and `Snooper` source folders are intentionally not included in this repository. They are required for a source build. Clone their upstream repositories into the repository root before building:

```powershell
git clone https://github.com/FabianFG/CUE4Parse.git CUE4Parse
git clone https://github.com/FModel/Snooper.git Snooper
```

The ready-to-run Windows release is available in GitHub Releases and does not require these source folders.
