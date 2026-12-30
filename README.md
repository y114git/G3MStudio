<!-- markdownlint-disable MD013 MD033 MD041 -->

<a id="readme-top"></a>

<p align="center">
  <img src="G3MStudio/Assets/G3MStudio_banner.png" alt="G3MStudio logo" width="650">
</p>

<h1 align="center">G3MStudio</h1>
<p align="center">
  Cross-platform GameMaker data file editor for Windows, macOS, Linux, and Android: sprites, sounds, objects, rooms, and GML code in one window.
</p>

<p align="center">
  <a href="https://github.com/y114git/G3MStudio/releases/latest"><img src="https://img.shields.io/github/v/release/y114git/G3MStudio?style=for-the-badge" alt="Latest release"></a>
  <a href="https://github.com/y114git/G3MStudio/releases"><img src="https://img.shields.io/github/downloads/y114git/G3MStudio/total?style=for-the-badge" alt="Total downloads"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/y114git/G3MStudio?style=for-the-badge" alt="License"></a>
  <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10">
  <img src="https://img.shields.io/badge/Avalonia-12-8B44AC?style=for-the-badge" alt="Avalonia 12">
  <img src="https://img.shields.io/badge/Desktop-Windows%20%7C%20macOS%20%7C%20Linux-4B5563?style=for-the-badge" alt="Desktop platforms">
  <img src="https://img.shields.io/badge/Mobile-Android%208%2B%20(beta)-3DDC84?style=for-the-badge&logo=android&logoColor=white" alt="Android 8 or newer, beta">
</p>

<p align="center">
  <a href="https://github.com/y114git/G3MStudio/releases/latest">Download</a>
  ·
  <a href="https://g3m.gitbook.io/g3m-wiki/g3mstudio">Wiki</a>
  ·
  <a href="https://github.com/y114git/G3MStudio/issues">Issues</a>
  ·
  <a href="https://discord.gg/2MFdvFfD9a">Discord</a>
  ·
  <a href="https://t.me/y_hometg">Telegram</a>
</p>

<p align="center">
  <a href="https://g3m.gitbook.io/g3m-wiki/g3mstudio/comparison">What is the difference between G3MStudio and UndertaleModTool?</a>
</p>

<p align="center">
  <img src="screenshots/room-editor.png" alt="G3MStudio editing a room" width="900">
  <br>
  <em>The room editor with layers, instances and views, next to the Explorer and the Inspector.</em>
</p>

<details>
<summary><strong>Table of Contents</strong></summary>

- [What Is G3MStudio](#what-is-g3mstudio)
- [Why G3MStudio](#why-g3mstudio)
- [A Closer Look](#a-closer-look)
- [Features](#features)
- [Download and First Start](#download-and-first-start)
- [Updating](#updating)
- [Privacy](#privacy)
- [The G3M Family](#the-g3m-family)
- [Build From Source](#build-from-source)
- [Credits and Thanks](#credits-and-thanks)
- [Legal](#legal)

</details>

## What Is G3MStudio

G3MStudio opens the data file of a finished GameMaker game (`data.win`, `.unx`, `.ios`, `.droid` and `audiogroupN.dat`) and lets you browse and change its sprites, sounds, objects, rooms, code, fonts, shaders and more. You edit, save, and run the game to test. No GameMaker project is needed.

It is made for modders, translators and tinkerers. Your changes can be saved as a project, shared as a `.g3mpatch` or a mod pack, and applied by [G3M](https://github.com/y114git/G3M) and [G3MTool](https://github.com/y114git/G3MTool).

G3MStudio changes game files. Work on a copy of your game and keep a backup of the data file.

## Why G3MStudio

- **One window for the whole file.** Explorer, tabs, Inspector, History, Git, Problems, Output and Usages dock where you want them, and layouts are saved. Dedicated editors cover sprites, rooms, sounds, code and other resources.
- **GML editing.** GML highlighting, completion, hover cards, live code checks, Find Usages, Rename Symbol across the file, Go To, and Compare With Original.
- **Recovery and history.** The journal records resource edits for undo and crash recovery. Data-file backups are configurable, and projects have snapshots and a Git panel.
- **It works with other modders.** Compare data files, merge patches, build mod packs and `.g3mpatch` files, and work on UndertaleModTool projects together with people who use UndertaleModTool.
- **Desktop and Android.** Windows, Linux and macOS builds come as portable ZIPs for x64 and arm64. The Android app is in beta. The interface comes in seven languages.
- **It is built on G3MLib.** The same library as G3MTool reads, writes, decompiles and patches the data, with automated tests in this repository.
- **Updates.** Help > Check for Updates offers a desktop ZIP or an Android APK for your device.
- **Crash reports.** Reports have personal details removed, and you can switch them off.

## A Closer Look

<details open>
<summary><strong>Show or hide the screenshots</strong></summary>

<p align="center">
  <img src="screenshots/code-editor.png" alt="The GML code editor with the Problems panel" width="900">
  <br>
  <em>The code editor shows GML with live checks in the Problems panel.</em>
</p>

<p align="center">
  <img src="screenshots/find-in-code.png" alt="Find in code across the whole game" width="900">
  <br>
  <em>Find in Code searches the whole game and previews replacements.</em>
</p>

<p align="center">
  <img src="screenshots/sprite-editor.png" alt="The sprite editor with onion skin and collision mask" width="900">
  <br>
  <em>The sprite editor with frames, onion skin, origin and collision mask.</em>
</p>

<p align="center">
  <img src="screenshots/audio-editor.png" alt="The audio editor with the waveform" width="900">
  <br>
  <em>The audio editor with waveform, region, volume and fades.</em>
</p>

</details>

## Features

| Area | What you can do |
| --- | --- |
| Code | Edit GML and assembly, use completion and hover cards, run live code checks, find usages, rename a symbol everywhere, replace numbers with asset names, compare with the original, find dead resources. |
| Graphics | Edit sprites and backgrounds with an image editor, import sprite strips, fit pictures on texture pages, edit tile sets, auto tiles, fonts and UI layers. |
| World | Edit rooms (layers, instances, tiles, views), objects and events, sequences, timelines, paths, particle systems, shaders, extensions and animation curves. |
| Audio | Replace, import and export sounds, edit them in an audio editor, record a sound, generate a sound effect, manage audio groups. |
| Projects | Work in workspaces and projects, save with backups, take snapshots, review history, recover after a crash, use the Git panel, merge outside changes. |
| Mods | Build `.g3mpatch` files and mod packs, compare data files, copy resources to another data file, open, edit and convert UndertaleModTool projects, open data inside archives, and rebuild Android APKs and split packages with a signing key. |
| Running | Run the game from the editor with run profiles, on Windows directly and on Linux and macOS through Proton or Wine. |
| Everything else | Command palette and Go To, hex view and raw chunks, strings editor, included files, themes, shortcuts, plugins, seven languages. |

The [wiki](https://g3m.gitbook.io/g3m-wiki/g3mstudio) documents every window, command and setting, with guides for the common jobs.

## Download and First Start

Download the zip for your system from the [Releases](https://github.com/y114git/G3MStudio/releases/latest) page. The file name is `G3MStudio-<OS>-<arch>-<version>.zip`.

| System | Zip name part | Program inside the zip |
| --- | --- | --- |
| Windows, Intel or AMD 64 bit | `Windows-x64` | `G3MStudio.exe` |
| Windows on ARM | `Windows-arm64` | `G3MStudio.exe` |
| Linux, 64 bit Intel or AMD | `Linux-x64` | `G3MStudio` |
| Linux on ARM | `Linux-arm64` | `G3MStudio` |
| macOS, Intel | `macOS-x64` | `G3MStudio.app` |
| macOS, Apple silicon | `macOS-arm64` | `G3MStudio.app` |

Unpack the desktop ZIP into a folder you can write to, then start the program. The updater needs write access to that folder.

- **Windows:** SmartScreen may block it. Click **More info**, then **Run anyway**.
- **macOS:** Open `G3MStudio.app` once and close the warning with **Done**. Then open **System Settings > Privacy & Security**, scroll down and click **Open Anyway**. If macOS still refuses, paste one line into Terminal and press Enter: `xattr -dr com.apple.quarantine ~/Downloads/G3MStudio.app` for the app in Downloads, or `xattr -dr com.apple.quarantine /Applications/G3MStudio.app` for the app in Applications. For another folder, type `xattr -dr com.apple.quarantine ` with the space at the end and drag `G3MStudio.app` onto the Terminal window.
- **Linux:** Run `chmod +x G3MStudio`. It needs `libfontconfig` and an X11 or Wayland session.

### Android (beta)

64-bit phones and tablets with Android 8 or newer run G3MStudio as an app. Open `G3MStudio-Android-arm64-<version>.apk` on the device (`Android-x64` for an Intel or AMD processor) and allow installing from that source. Studio asks for all-files access so it can work directly in game and project folders. You can decline and open files through Android's picker. The Android Git panel uses HTTPS remotes. Running games from the editor and applying FGK-compressed xdelta patches are desktop features.

See [Install](https://g3m.gitbook.io/g3m-wiki/g3mstudio/getting-started/install) and [First launch](https://g3m.gitbook.io/g3m-wiki/g3mstudio/getting-started/first-launch) in the wiki.

## Updating

Choose **Help > Check for Updates...**. G3MStudio offers a newer stable release for your system, downloads the zip, checks it against the SHA-256 digest that GitHub publishes, and asks about unsaved edits before it restarts. On desktop, the updater replaces the program and starts it. If it cannot start the new version, it restores the previous one. On Android, Studio downloads the APK, checks its digest and opens the system installer.

Stable releases only are offered by default. Turn on **Settings > Files > Also offer pre-releases when checking for updates** to include pre-releases. A version lower than the one you run is never offered. Your settings live in the data folder, not next to the program, so an update never touches them. See [Updating](https://g3m.gitbook.io/g3m-wiki/g3mstudio/getting-started/updating).

## Privacy

Anonymous crash reports and usage statistics are selected by default. You can switch them off in the welcome window or in **Settings > Privacy**. Sending starts after you finish setup. A report holds no file contents, no user name and no IP address, and paths are shortened. Nothing is sent from a build without keys. See [Privacy and crash reports](https://g3m.gitbook.io/g3m-wiki/g3mstudio/settings/privacy) for the full list of what is sent.

## The G3M Family

| Project | What it is |
| --- | --- |
| [G3M](https://github.com/y114git/G3M) | Desktop mod manager for GameMaker games. |
| [G3MTool](https://github.com/y114git/G3MTool) | GUI and command line tool for patching, merging and inspecting data files. |
| [G3MLib](https://github.com/y114git/G3MLib) | The .NET library that reads, writes, decompiles and patches GameMaker data files. G3MStudio uses G3MLib 1.2.0. |
| [G3MWiki](https://g3m.gitbook.io/g3m-wiki) | Documentation for all of them. |

## Build From Source

For a desktop build, install the .NET 10 SDK.

```bash
dotnet build G3MStudio.slnx
dotnet run --project G3MStudio
dotnet test G3MStudio.slnx
```

For Android, install the .NET Android workload and Android SDK, build the native libgit2 library with `G3MStudio.Android/native/build-libgit2.sh`, then build `G3MStudio.Android/G3MStudio.Android.csproj` for `android-arm64` or `android-x64`.

Release zips come from the manual `Build and Release G3MStudio` workflow. It builds the six zips and the two Android packages, starts each zip as a smoke test, and can publish a release. The release tag is the version of the zips, for example `1.3.0`, which is what the updater looks for.

## Credits and Thanks

G3MStudio would not exist without [UndertaleModTool](https://github.com/UnderminersTeam/UndertaleModTool) and the Underminers team. G3MLib, the library under G3MStudio, includes code derived from UndertaleModLib (GPL-3.0) and from [Underanalyzer](https://github.com/UnderminersTeam/Underanalyzer) (MPL-2.0), and years of their work on the GameMaker data format are what made it possible.

Thank you to everyone who contributed to [UndertaleModTool](https://github.com/UnderminersTeam/UndertaleModTool/graphs/contributors) and [Underanalyzer](https://github.com/UnderminersTeam/Underanalyzer/graphs/contributors), and to the modding community for the reports and ideas.

## Legal

- [`LICENSE`](LICENSE) (GPL-3.0-only)
- [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt)

G3MStudio is an independent tool. It is not affiliated with or endorsed by YoYo Games or the makers of any game it can open. It contains no game content.

<p align="right"><a href="#readme-top">Back to top</a></p>
