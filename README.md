# GameLauncher-DownloadWaechter

**Deutsch** | [English](README.en.md)

Wartet, bis deine Spiele-Downloads fertig sind, und fährt den PC danach herunter oder versetzt ihn in den Energiesparmodus. Unterstützt Steam, Epic Games, GOG Galaxy, Ubisoft Connect, die EA app und die Xbox-App.

Es gibt zwei Varianten: eine Windows-App mit Oberfläche und ein PowerShell-Skript. Beide sind auf Deutsch und Englisch verfügbar.

<img width="750" height="1011" alt="image" src="https://github.com/user-attachments/assets/3a438847-45c0-43d4-a6b9-2dad1be7bcca" />

## Funktionen

- Überwacht sechs Clients, einzeln an- und abwählbar
- Danach herunterfahren, in den Energiesparmodus gehen oder den PC anlassen
- Aktiviert während der Downloads den Energieplan „Energiesparmodus“ und am Ende den Plan deiner Wahl
- Verhindert, dass der PC während der Downloads von selbst in den Standby geht
- Findet Spieleordner auf allen festen Laufwerken automatisch
- Countdown vor der Aktion, der sich abbrechen lässt
- Testlauf, bei dem der PC anbleibt

> [!WARNING]
> Ist der PC gesperrt, wird das Herunterfahren erzwungen, weil Windows es sonst ablehnt. Nicht gespeicherte Daten in offenen Programmen gehen dann verloren.

## Voraussetzungen

- Windows, 64 Bit (getestet unter Windows 11)
- Für die App: .NET Framework 4.8, in Windows 11 enthalten
- Für das Skript: Windows PowerShell 5.1 oder PowerShell 7

## App

1. `bin\GameLauncher-DownloadWaechter.exe` starten.
2. Download im jeweiligen Client starten, er erscheint in der App von selbst.
3. Aktion und Energieplan wählen und auf **Überwachung starten** klicken.

Das Fenster muss offen bleiben. Wird es geschlossen, bleibt der PC nach den Downloads an.

Schwellenwerte, Wartezeiten und der Testlauf stehen unter **Weitere Einstellungen**. Die Sprache richtet sich nach Windows und lässt sich oben rechts umschalten.

## Skript

Das Skript liegt im Ordner `source`. Die Beispiele gelten, wenn PowerShell dort geöffnet ist.

```powershell
# Alle Clients prüfen und per Menü fragen, was danach passieren soll
.\GameLauncher-DownloadWaechter.ps1

# Nur Steam und Epic, danach ohne Rückfrage herunterfahren
.\GameLauncher-DownloadWaechter.ps1 -Launcher Steam,Epic -Aktion Herunterfahren

# Am Ende den Plan "Ausbalanciert" aktivieren und in den Energiesparmodus gehen
.\GameLauncher-DownloadWaechter.ps1 -Aktion Energiesparen -EnergieplanDanach Ausbalanciert

# Testlauf ohne Planwechsel, Herunterfahren oder Energiesparmodus
.\GameLauncher-DownloadWaechter.ps1 -WhatIf

# Englische Ausgabe und englische Parameter
.\GameLauncher-DownloadWaechter.ps1 -Language en -Action Shutdown
```

Blockiert Windows das heruntergeladene Skript, hilft je nach Ausführungsrichtlinie:

```powershell
Unblock-File .\GameLauncher-DownloadWaechter.ps1
powershell -ExecutionPolicy Bypass -File .\GameLauncher-DownloadWaechter.ps1
```

### Parameter

| Deutsch | Englisch | Standard | Bedeutung |
|---|---|---|---|
| `-Aktion` | `-Action` | `Menue` | `Menue`, `Herunterfahren`, `Energiesparen`, `Nichts` (englisch `Menu`, `Shutdown`, `Sleep`, `Nothing`) |
| `-Launcher` | `-Launcher` | alle | `Steam`, `Epic`, `GOG`, `Ubisoft`, `EA`, `Xbox` |
| `-Sprache` | `-Language` | wie Windows | `de` oder `en` |
| `-EnergieplanDanach` | `-PowerPlanAfter` | Rückfrage im Menü, sonst vorheriger Plan | `Vorheriger` (`Previous`), Name oder GUID eines Plans |
| `-IntervallSekunden` | `-IntervalSeconds` | 15 | Abstand zwischen zwei Prüfungen |
| `-RuheSekunden` | `-QuietSeconds` | 90 | So lange muss alles fertig sein, bevor die Aktion startet |
| `-LeerlaufSekunden` | `-IdleSeconds` | 600 | Alle außer Steam: Zeit ohne nennenswerte Schreibaktivität, bis ein Client als fertig gilt |
| `-SchwelleKBs` | `-ThresholdKBs` | 200 | Schreibrate, ab der ein Client als aktiv gilt |
| `-SchwelleGogKBs` | `-GogThresholdKBs` | 1000 | Eigene Schwelle für GOG Galaxy |
| `-CountdownSekunden` | `-CountdownSeconds` | 60 | Bedenkzeit vor der Aktion, ein Tastendruck bricht ab |
| `-MaxWarteStunden` | `-MaxWaitHours` | 6 | Beendet das Warten ohne Aktion, wenn so lange nur pausierte oder nicht lesbare Downloads übrig sind; 0 wartet unbegrenzt |
| `-Erzwingen` | `-Force` | aus | Schließt beim Herunterfahren auch Programme mit ungespeicherten Daten |
| `-SteamPfad` | `-SteamPath` | automatisch | Steam-Ordner |
| `-SpieleOrdner` | `-GameFolders` | automatisch | Zusätzliche Spieleordner, etwa auf Netzlaufwerken |
| `-NeuSuchen` | `-Rescan` | aus | Durchsucht die Laufwerke sofort neu |
| `-NetzwerkErlauben` | `-AllowNetwork` | aus | Lässt Netzwerkpfade aus den Launcher-Dateien zu |
| `-CacheLoeschen` | `-ClearCache` | aus | Löscht die gespeicherte Liste der Spieleordner und beendet das Skript |

Für die Aufgabenplanung oder andere Umgebungen ohne bedienbare Konsole `-CountdownSekunden 0` setzen.

## So werden Downloads erkannt

| Client | Grundlage |
|---|---|
| Steam | Status aus den Steam-Dateien |
| Epic, Ubisoft, EA | Unfertige Dateien und Schreibaktivität des Clients |
| Xbox | Windows-Warteschlange und Schreibaktivität von Gaming Services und Xbox-App |
| GOG Galaxy | Nur Schreibaktivität des Clients |

## Bekannte Grenzen

- **GOG und Xbox:** Ein pausierter oder hängender Download ist nicht sicher von einem fertigen zu unterscheiden und kann nach der Leerlaufzeit als fertig gelten.
- **Langsame Leitung:** Lädt GOG langsamer als 1000 KB/s oder ein anderer Client langsamer als 200 KB/s, die jeweilige Schwelle verkleinern. Steam ist davon nicht betroffen.
- **Steam-Fortschritt:** Steam speichert ihn nicht laufend. Zwischenwerte sind geschätzt und mit „ca.“ markiert.
- **Pausierte Downloads:** Was beim Start schon pausiert ist, wird nicht abgewartet.

## App selbst bauen

Es wird nur der C#-Compiler gebraucht, der in Windows enthalten ist:

```powershell
powershell -ExecutionPolicy Bypass -File .\source\Build.ps1
```

Die EXE liegt danach im Ordner `bin`.

## Aufbau

```text
bin/
  GameLauncher-DownloadWaechter.exe   Windows-App
source/
  GameLauncher-DownloadWaechter.ps1   PowerShell-Skript
  Kern.cs                             Erkennung, Energiepläne, Herunterfahren
  Programm.cs                         Steuerung der Oberfläche
  Fenster.xaml                        Aufbau des Fensters
  Sprache.cs                          Umschaltung Deutsch und Englisch
  Fortschritt.cs                      Geschätzter Steam-Fortschritt
  Build.ps1                           Erstellt Symbol, Manifest und EXE
```

## Gespeicherte Daten

Einstellungen der App und die Liste der gefundenen Spieleordner liegen in `%LOCALAPPDATA%\GameLauncher-DownloadWaechter`. Der Ordner kann gelöscht werden, solange keine Überwachung läuft.

## KI-Hinweis

Code und Dokumentation dieses Projekts wurden größtenteils mit KI erstellt (Perplexity Computer). Sie können Fehler enthalten. Prüfe den Code vor dem Einsatz und probiere ihn zuerst im Testlauf aus.

## Lizenz

[MIT](LICENSE)
