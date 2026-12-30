# GameLauncher-DownloadWaechter

[Deutsch](README.md) | **English**

Waits until your game downloads have finished, then shuts the PC down or puts it to sleep. Supports Steam, Epic Games, GOG Galaxy, Ubisoft Connect, the EA app and the Xbox app.

There are two versions: a Windows app with a graphical interface and a PowerShell script. Both are available in German and English. ("Download-Wächter" is German for "download watcher".)

<img width="755" height="997" alt="image" src="https://github.com/user-attachments/assets/dea21b44-13da-4e86-861a-6a6ee2f4606b" />


## Features

- Monitors six clients, each of which can be switched on or off
- Afterwards shuts down, goes to sleep or leaves the PC on
- Activates the Windows "Power saver" plan during downloads and the plan of your choice at the end
- Keeps the PC from going to standby on its own during downloads
- Finds game folders on all fixed drives automatically
- Countdown before the action, which can be cancelled
- Test run that leaves the PC on

> [!WARNING]
> If the PC is locked, shutdown is forced, because Windows refuses it otherwise. Unsaved data in open programs will then be lost.

## Requirements

- 64-bit Windows (tested on Windows 11)
- For the app: .NET Framework 4.8, included in Windows 11
- For the script: Windows PowerShell 5.1 or PowerShell 7

## App

1. Start `bin\GameLauncher-DownloadWaechter.exe`.
2. Start a download in your client. It shows up in the app by itself.
3. Choose the action and power plan, then click **Start monitoring**.

Keep the window open. If you close it, the PC stays on after the downloads.

Thresholds, waiting times and the test run are under **More settings**. The language follows Windows and can be switched at the top right.

## Script

The script is in the `source` folder. The examples assume PowerShell is open there.

```powershell
# Check all clients and ask in a menu what to do afterwards
.\GameLauncher-DownloadWaechter.ps1

# Only Steam and Epic, then shut down without asking
.\GameLauncher-DownloadWaechter.ps1 -Launcher Steam,Epic -Action Shutdown

# Restore the previous power plan at the end and go to sleep
.\GameLauncher-DownloadWaechter.ps1 -Action Sleep -PowerPlanAfter Previous

# Test run without changing the power plan, shutting down or going to sleep
.\GameLauncher-DownloadWaechter.ps1 -WhatIf

# English output, regardless of the Windows language
.\GameLauncher-DownloadWaechter.ps1 -Language en
```

If Windows blocks the downloaded script, one of these helps, depending on your execution policy:

```powershell
Unblock-File .\GameLauncher-DownloadWaechter.ps1
powershell -ExecutionPolicy Bypass -File .\GameLauncher-DownloadWaechter.ps1
```

For the built-in help, run `Get-Help .\GameLauncher-DownloadWaechter.ps1 -Full`.

### Parameters

The English names are aliases of the German ones. Both always work.

| English | German | Default | Meaning |
|---|---|---|---|
| `-Action` | `-Aktion` | `Menu` | `Menu`, `Shutdown`, `Sleep`, `Nothing` (German `Menue`, `Herunterfahren`, `Energiesparen`, `Nichts`) |
| `-Launcher` | `-Launcher` | all | `Steam`, `Epic`, `GOG`, `Ubisoft`, `EA`, `Xbox` |
| `-Language` | `-Sprache` | same as Windows | `de` or `en`. Without it, the output is German on German Windows and English everywhere else |
| `-PowerPlanAfter` | `-EnergieplanDanach` | asked in the menu, otherwise the previous plan | `Previous` (`Vorheriger`), name or GUID of a plan |
| `-IntervalSeconds` | `-IntervallSekunden` | 15 | Time between two checks |
| `-QuietSeconds` | `-RuheSekunden` | 90 | How long everything must stay finished before the action starts |
| `-IdleSeconds` | `-LeerlaufSekunden` | 600 | All except Steam: time without notable write activity until a client counts as finished |
| `-ThresholdKBs` | `-SchwelleKBs` | 200 | Write rate from which a client counts as active |
| `-GogThresholdKBs` | `-SchwelleGogKBs` | 1000 | Separate threshold for GOG Galaxy |
| `-CountdownSeconds` | `-CountdownSekunden` | 60 | Time to cancel before the action by pressing any key |
| `-MaxWaitHours` | `-MaxWarteStunden` | 6 | Stops waiting without any action once only paused or unreadable downloads have been left for this long; 0 waits forever |
| `-Force` | `-Erzwingen` | off | Also closes programs with unsaved data when shutting down |
| `-SteamPath` | `-SteamPfad` | automatic | Steam folder |
| `-GameFolders` | `-SpieleOrdner` | automatic | Additional game folders, for example on network drives |
| `-Rescan` | `-NeuSuchen` | off | Searches the drives again right away |
| `-AllowNetwork` | `-NetzwerkErlauben` | off | Accepts network paths from the launcher files |
| `-ClearCache` | `-CacheLoeschen` | off | Deletes the saved list of game folders and exits |

For Task Scheduler or other environments without an interactive console, set `-CountdownSeconds 0`.

## How downloads are detected

| Client | Based on |
|---|---|
| Steam | Status from Steam's own files |
| Epic, Ubisoft, EA | Unfinished files and write activity of the client |
| Xbox | Windows queue and write activity of Gaming Services and the Xbox app |
| GOG Galaxy | Write activity of the client only |

## Known limitations

- **GOG and Xbox:** A paused or stalled download cannot be told apart reliably from a finished one and may count as finished after the idle time.
- **Slow connection:** If GOG downloads slower than 1000 KB/s, or another client slower than 200 KB/s, lower the matching threshold. Steam is not affected.
- **Steam progress:** Steam does not save it continuously. Values in between are estimates marked "approx.".
- **Paused downloads:** Anything already paused at the start is not waited for.

## Building the app

You only need the C# compiler that is included in Windows:

```powershell
powershell -ExecutionPolicy Bypass -File .\source\Build.ps1
```

The EXE is then in the `bin` folder.

## Structure

```text
bin/
  GameLauncher-DownloadWaechter.exe   Windows app
source/
  GameLauncher-DownloadWaechter.ps1   PowerShell script
  Kern.cs                             Detection, power plans, shutdown
  Programm.cs                         Window logic
  Fenster.xaml                        Window layout
  Sprache.cs                          Switching between German and English
  Fortschritt.cs                      Estimated Steam progress
  Build.ps1                           Creates the icon, manifest and EXE
```

Comments in the source code are in German.

## Stored data

The app settings and the list of game folders found are stored in `%LOCALAPPDATA%\GameLauncher-DownloadWaechter`. You can delete this folder as long as no monitoring is running.

## AI notice

The code and documentation of this project were largely created with AI (Perplexity Computer). They may contain errors. Review the code before using it and try the test run first.

## License

[MIT](LICENSE)
