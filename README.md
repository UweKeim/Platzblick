# Platzblick

[Download for Windows x64](https://platzblick.uwe.co/en/) · [Release history](https://platzblick.uwe.co/en/releases/) · [Deutsch](https://platzblick.uwe.co/de/) · [Français](https://platzblick.uwe.co/fr/) · [Español](https://platzblick.uwe.co/es/) · [Português (Brasil)](https://platzblick.uwe.co/pt/) · [Italiano](https://platzblick.uwe.co/it/) · [Nederlands](https://platzblick.uwe.co/nl/) · [Polski](https://platzblick.uwe.co/pl/) · [Українська](https://platzblick.uwe.co/uk/) · [Türkçe](https://platzblick.uwe.co/tr/) · [Русский](https://platzblick.uwe.co/ru/) · [Svenska](https://platzblick.uwe.co/sv/) · [Čeština](https://platzblick.uwe.co/cs/) · [Română](https://platzblick.uwe.co/ro/) · [Ελληνικά](https://platzblick.uwe.co/el/) · [Bahasa Indonesia](https://platzblick.uwe.co/id/) · [Bahasa Melayu](https://platzblick.uwe.co/ms/) · [Tiếng Việt](https://platzblick.uwe.co/vi/) · [ไทย](https://platzblick.uwe.co/th/) · [日本語](https://platzblick.uwe.co/ja/) · [한국어](https://platzblick.uwe.co/ko/) · [简体中文](https://platzblick.uwe.co/zh-hans/) · [繁體中文](https://platzblick.uwe.co/zh-hant/) · [العربية](https://platzblick.uwe.co/ar/) · [עברית](https://platzblick.uwe.co/he/) · [MIT license](LICENSE)

Platzblick shows which files and folders take up space on a Windows PC. Start with a drive or folder, expand the largest entries and search while the scan runs. The view tracks changes on disk. A separate process scans directories so the window stays usable.

The app is available in English, German, French, Spanish, Brazilian Portuguese, Italian, Dutch, Polish, Ukrainian, Turkish, Russian, Swedish, Czech, Romanian, Greek, Indonesian, Malay, Vietnamese, Thai, Japanese, Korean, Simplified Chinese, Traditional Chinese, Arabic and Hebrew. You can adjust the text size and choose a light or dark theme or follow your system settings. Scans stay on your computer. You can move individual items to the Recycle Bin or permanently delete them after confirmation. Use the Up and Down arrows or Page Up and Page Down to read a long path before confirming. Tab moves between the action and Cancel.

## Feedback

Choose **Give feedback** in the app or open the [English](https://platzblick.uwe.co/en/feedback/), [German](https://platzblick.uwe.co/de/feedback/), [French](https://platzblick.uwe.co/fr/avis/), [Spanish](https://platzblick.uwe.co/es/opinion/), [Portuguese](https://platzblick.uwe.co/pt/opiniao/), [Italian](https://platzblick.uwe.co/it/feedback/), [Dutch](https://platzblick.uwe.co/nl/feedback/), [Polish](https://platzblick.uwe.co/pl/opinie/), [Ukrainian](https://platzblick.uwe.co/uk/vidhuk/), [Turkish](https://platzblick.uwe.co/tr/geri-bildirim/), [Russian](https://platzblick.uwe.co/ru/otzyv/), [Swedish](https://platzblick.uwe.co/sv/feedback/), [Czech](https://platzblick.uwe.co/cs/zpetna-vazba/), [Romanian](https://platzblick.uwe.co/ro/feedback/), [Greek](https://platzblick.uwe.co/el/scholia/), [Indonesian](https://platzblick.uwe.co/id/umpan-balik/), [Malay](https://platzblick.uwe.co/ms/maklum-balas/), [Vietnamese](https://platzblick.uwe.co/vi/phan-hoi/), [Thai](https://platzblick.uwe.co/th/feedback/), [Japanese](https://platzblick.uwe.co/ja/feedback/), [Korean](https://platzblick.uwe.co/ko/feedback/), [Simplified Chinese](https://platzblick.uwe.co/zh-hans/feedback/), [Traditional Chinese](https://platzblick.uwe.co/zh-hant/feedback/), [Arabic](https://platzblick.uwe.co/ar/feedback/) or [Hebrew](https://platzblick.uwe.co/he/feedback/) feedback page. Send a private message without an account or start a public GitHub issue. Private messages go to the project's server, which emails them to the maintainer. Only attach screenshots you have checked for private details. You can black out areas before sending.

In Settings, you can choose to run as administrator at startup. Declining the Windows prompt keeps Platzblick open with standard permissions. Official builds also check for updates in administrator mode. Windows Explorer starts the updater with standard permissions for the same user.

The optional error log is off by default. It keeps up to eight errors in memory until you turn it off or close the window. Preview the log and opt in separately for each private report. GitHub issues never include the log automatically.

## Build and run

Use Windows x64 with the .NET 11 SDK and PowerShell 7. The WPF application uses the Windows and .NET libraries. Open `Platzblick.slnx` in Visual Studio or run the following commands from the repository root.

```powershell
dotnet build Platzblick.slnx -c Release
dotnet run --project source/Platzblick -- "C:\Program Files"
```

Run `./publish.ps1` to build a standalone executable in `artifacts/win-x64-<version>/Platzblick.exe`. The app includes the .NET desktop runtime. It extracts the bundled files on first launch.

Local builds keep their settings in `%LOCALAPPDATA%\Platzblick.Dev` and do not check for official updates. For signed builds with the built-in updater, use the [project website](https://platzblick.uwe.co/en/).

## Tests

Run `./test.ps1` in an interactive Windows session with the Recycle Bin enabled. File operations, including permanent deletion and recovery from the Recycle Bin, use temporary test data. To compare a scan with an independent file count, supply a stable, readable folder.

```powershell
./test.ps1 -ReferenceFolder "C:\Program Files\dotnet"
```

## Source releases

Each published version has a matching Git tag, starting with `v0.4.2`. This repository contains the Windows application, scanner, tests and build instructions. The release notes are embedded from [releases.json](source/Platzblick/releases.json). The [MIT license](LICENSE) applies to the source distributed here.
