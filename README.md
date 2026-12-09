# Steam Workshop Browser

[Русская версия](README.ru.md) | **English**

[![Latest release](https://img.shields.io/github/v/release/wssssgiro/steam-workshop-browser?label=release)](https://github.com/wssssgiro/steam-workshop-browser/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/wssssgiro/steam-workshop-browser/total?label=downloads)](https://github.com/wssssgiro/steam-workshop-browser/releases)
[![License](https://img.shields.io/github/license/wssssgiro/steam-workshop-browser?label=license)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)](https://github.com/wssssgiro/steam-workshop-browser/releases/latest)

A Steam Workshop browser and mod downloader for Windows: a built-in Workshop browser,
a cart, a download queue, an installed-mods manager, and update checks.

![Steam Workshop Browser](demo.gif)

## Features

- **Built-in Workshop browser** (WebView2) with an "Add" button right on mod cards.
- **Cart and batch import**: mod links, mod lists, and entire Workshop collections.
- **Multiple download channels**: SteamKit → SteamCMD → direct URL → public mirrors,
  automatically falling back to the next channel on failure.
- **Mirror rotation**: if one mirror is down, the app tries the others and remembers
  the working one; errors are reported accurately (DNS, 429, 5xx).
- **Resumable downloads** for large mods, chunk by chunk (`.swbpart` / `.swbstate`),
  with pause, cancel, and retry.
- **Integrity check** after download — the result is compared against Workshop sizes.
- **Per-game folders**: separate destination path and folder-naming rule for each AppID.
- **Installed mods manager**: scan folders, delete mods, open the mod page.
- **Download history** and **mod update checks** (compares stored manifests with the current ones).
- **Progress with speed and ETA**, queue-finished notification, and a tray icon.
- **Dark and light themes**, English and Russian UI, interface scale.
- **Application update check** against the latest GitHub release.

## Requirements

- Windows 10/11 (x64)
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) — only for builds
  that are not self-contained
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) — usually
  already installed with Windows
- The game you download mods for must be in your Steam library, because Valve only serves
  Workshop files to game owners. Without owning the game, only titles that allow anonymous
  downloads will work.

## Building from source

```powershell
git clone https://github.com/wssssgiro/steam-workshop-browser.git
cd steam-workshop-browser
dotnet build SteamWorkshopBrowser/SteamWorkshopBrowser.csproj -c Release
```

Run the built application:

```powershell
.\SteamWorkshopBrowser\bin\Release\net8.0-windows\win-x64\SteamWorkshopBrowser.exe
```

Publish a ready-to-use folder:

```powershell
# compact build (~5 MB): requires the .NET 8 Desktop Runtime to be installed
dotnet publish SteamWorkshopBrowser/SteamWorkshopBrowser.csproj -c Release -r win-x64 --self-contained false -o dist

# self-contained build (~65 MB): the runtime is bundled, nothing else to install
dotnet publish SteamWorkshopBrowser/SteamWorkshopBrowser.csproj -c Release -r win-x64 --self-contained true -o dist-full
```

## Where data is stored

`%LOCALAPPDATA%\SteamWorkshopBrowser`

- `settings.json` — settings and per-game profiles
- `history.json` — download history
- `logs\` — daily logs
- `staging\` — temporary download files

By default mods are saved to `Documents\SteamWorkshopMods\<AppID>\`.

## Project structure

```text
SteamWorkshopBrowser/
├── Models/        settings, mod, and download models
├── Services/      Steam API, SteamKit, SteamCMD, mirrors, download orchestrator
├── ViewModels/    MVVM view models
├── Views/         XAML windows (main, login, batch import)
├── Helpers/       converters, file utilities, dark title bar
└── Resources/     styles, ru/en strings, Workshop JS injection
```

## Limitations and legal notice

- This project is not affiliated with Valve and does not distribute mod content. It only
  downloads files your account already has access to.
- Bypassing Steam age gates and downloading content without rights may violate the Steam
  Subscriber Agreement. Use at your own risk.
- Mirrors are third-party services; their availability and behaviour are outside this
  project's control.

## License

[MIT](LICENSE)
