# BoundRealms / SBG Mod Switcher (source code)

Source code of **SBGModSwitcher.exe**, a mod installer for God of War Ragnarök (PC) mod packs. **BoundRealms** is the
name the app shows. The file, the settings folder and this repo keep the old name. Unofficial fan project.

You download the app once. Then you install mod packs with it (for example
[Straight To Tyr](https://www.nexusmods.com/godofwarragnarok/mods/292)). A mod pack is a data-only zip: patch
recipes and Lua files, no programs. The app checks each pack, shows what it will change, and turns its mods on
and off. It builds each modded file from the player's own game files, so it ships **no game files**. The
mods need the SBG loader: it is in the zip, and the app puts it into the game. A player who has GoWR MIO presses one button:
the app moves it to a safe place and can put it back.

This repo holds the app's code and the finished SBG loader (`src/loader/version.dll`, with its own license beside it).
It holds no mods, no mod packs and no game data.

## Build

Needs Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```
dotnet publish src/ModSwitcher2.csproj -c Release -r win-x64 --self-contained true -o out -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:ContinuousIntegrationBuild=true -p:Deterministic=true
```

The result is `out/SBGModSwitcher.exe` and beside it the folders `loader` (the SBG loader), `pictures` and `licenses`. All are in
the release zip.

## Layout

- `src/`: the WPF app (C#, .NET 8).
  - `HomeView.cs`, `ModsView.cs`, `ModCard.cs`, `HelpView.cs`, `SettingsLook.cs`: the pages. `Palette.cs`: the three themes.
  - `LivingArt.cs`, `Motion.cs`, `shaders/`: the moving picture on Home. The `.hlsl` sources lie beside the compiled `.ps` files.
  - `PackManifest.cs`, `PackInstaller.cs`, `PackScan.cs`, `PackBatch*.cs`: check, add, update and remove mod packs, one or many.
  - `GuideView.cs`: the first-start guide (game folder, mod loader, first mod).
  - `LoaderInstall.cs`, `LoaderSwitch.cs`: put the SBG loader into the game, update it and take it out.
  - `Apply.cs`, `Recipe.cs`: turn mods on and off from patch recipes.
- `switcher/GowrTools.cs`: shared helpers (LZ4, wad size table, hashes). The `.csproj` links it in.

The experimental Lab (`src/Lab.cs`, `src/LabView.cs`) is a stub here. Releases never show it.

## Download

- [Nexus Mods](https://www.nexusmods.com/godofwarragnarok/mods/297): the release zip.
- [GitHub Releases](https://github.com/skillboundgamer/SBGModSwitcher/releases): the same files.

Signed releases are built by this repo's GitHub Actions workflow (`.github/workflows/build.yml`) from the code here
and signed through SignPath. See the code signing policy below.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

Team roles:
- Committers and reviewers: [skillboundgamer](https://github.com/skillboundgamer)
- Approvers: [skillboundgamer](https://github.com/skillboundgamer)

Only files built by this repo's GitHub Actions workflow from this repo's source code are signed.

Privacy policy: this program will not transfer any information to other networked systems unless specifically
requested by the user or the person installing or operating it. The app never sends a report by itself: a problem
report is a text you read first and paste yourself. The GitHub build asks GitHub for the newest version once at start
(you can turn that off in Settings) and downloads it only when you say so. The Nexus build holds no network code. A web
link opens in your browser only when you click a link button.

## Licence

MIT, see `LICENSE.txt`. Credits: `CREDITS.md`.

The licence covers the SBG Mod Switcher's own code and files only. The SBG loader in `src/loader` has its own license:
free to use, please ask before you share it (`src/loader/LICENSE.txt`). The MIT licence gives no rights to God of War Ragnarök or any
of its files, which belong to Sony Interactive Entertainment. The app builds its mods from the user's own game files.
