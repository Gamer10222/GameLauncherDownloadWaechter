#Requires -Version 5.1

<#
.SYNOPSIS
    Wartet auf laufende Downloads von Steam, Epic Games, GOG Galaxy, Ubisoft
    Connect, EA app und Xbox-App und fährt den PC danach herunter oder versetzt
    ihn in den Energiesparmodus.
.DESCRIPTION
    Steam: Status kommt aus den Steam-Dateien. Weil Steam den Fortschritt dort nicht
    laufend speichert, ist er dazwischen geschätzt und mit "ca." markiert.
    Xbox: Windows-Warteschlange plus Schreibaktivität von Gaming Services und Xbox-App.
    Epic, Ubisoft und EA: unfertige Dateien plus Schreibaktivität des Clients.
    GOG Galaxy: nur Schreibaktivität des Clients.

    Bei GOG und Xbox lässt sich ein fertiger Download nicht sicher von einem
    hängenden unterscheiden. Dort gilt deshalb eine längere Wartezeit.

    Fragt vor dem Warten, welcher Energieplan am Ende gelten soll. Bei Strg+C
    oder einem Fehler kommt der vorherige Plan zurück.

    Läuft in Windows PowerShell 5.1 und PowerShell 7. Unter PowerShell 7 erledigt
    Windows PowerShell 5.1 im Hintergrund die Xbox-Abfrage.
.PARAMETER Aktion
    Menue (Standard), Herunterfahren, Energiesparen oder Nichts.
.PARAMETER Launcher
    Welche Clients geprüft werden. Standard: alle.
.PARAMETER IntervallSekunden
    Abstand zwischen zwei Prüfungen. So lange dauert beim Start höchstens die
    Messung; sie endet früher, sobald ein Download erkannt ist.
.PARAMETER RuheSekunden
    So lange muss alles fertig sein, bevor die Aktion startet.
.PARAMETER LeerlaufSekunden
    Alle außer Steam: Erst nach dieser Zeit ohne nennenswerte
    Schreibaktivität gilt der Client als fertig. Standard: 600 Sekunden.
    Ohne Internetverbindung läuft die Zeit nicht.
.PARAMETER SchwelleKBs
    Ab dieser Schreibrate (KB/s) gilt ein Client als aktiv. Bei sehr langsamer
    Leitung verkleinern. Für GOG gilt -SchwelleGogKBs.
.PARAMETER SchwelleGogKBs
    Eigene Schwelle für GOG Galaxy, weil der Client auch ohne Download Daten
    schreibt. Lädt GOG langsamer als 1000 KB/s, den Wert verkleinern.
.PARAMETER CountdownSekunden
    Bedenkzeit vor der Aktion; ein Tastendruck bricht ab. Ohne bedienbare
    Konsole (z. B. Aufgabenplanung) startet das Skript nur mit dem Wert 0.
.PARAMETER EnergieplanDanach
    Energieplan am Ende: Vorheriger, der Name eines Plans oder seine GUID.
    Ohne Angabe fragt das Menü danach; mit -Aktion gilt der vorherige Plan.
.PARAMETER MaxWarteStunden
    Beendet das Warten ohne Aktion, wenn so lange nur noch pausierte oder nicht
    lesbare Downloads übrig sind. 0 wartet unbegrenzt.
.PARAMETER Erzwingen
    Schließt beim Herunterfahren auch Programme mit ungespeicherten Daten.
    Ist der PC gesperrt, geschieht das auch ohne den Schalter, weil Windows das
    Herunterfahren sonst ablehnt.
.PARAMETER SteamPfad
    Steam-Ordner, falls er nicht automatisch gefunden wird.
.PARAMETER SpieleOrdner
    Normalerweise nicht nötig: EA- und Ubisoft-Ordner werden auf allen festen
    Laufwerken automatisch gesucht. Nur für Sonderfälle wie Netzlaufwerke.
.PARAMETER NeuSuchen
    Durchsucht die Laufwerke sofort neu. Sonst gilt das gespeicherte Ergebnis
    bis zu sieben Tage oder bis sich die Laufwerke ändern.
.PARAMETER NetzwerkErlauben
    Lässt auch Netzwerkpfade aus den Launcher-Dateien zu. Ohne den Schalter werden
    sie übersprungen; -SteamPfad und -SpieleOrdner dürfen immer im Netz liegen.
.PARAMETER CacheLoeschen
    Löscht die gespeicherte Liste der Spieleordner und beendet das Skript. Sie
    liegt in %LOCALAPPDATA%\GameLauncher-DownloadWaechter.
.EXAMPLE
    .\GameLauncher-DownloadWaechter.ps1
    Prüft alle Clients und fragt, was nach den Downloads passieren soll.
.EXAMPLE
    .\GameLauncher-DownloadWaechter.ps1 -Launcher Steam,Epic -Aktion Herunterfahren
    Prüft nur Steam und Epic und fährt danach ohne Rückfrage herunter.
.EXAMPLE
    .\GameLauncher-DownloadWaechter.ps1 -Aktion Energiesparen -EnergieplanDanach Ausbalanciert
    Aktiviert am Ende den Plan "Ausbalanciert" und versetzt den PC in den Energiesparmodus.
.EXAMPLE
    .\GameLauncher-DownloadWaechter.ps1 -WhatIf
    Testlauf: ohne Planwechsel, Standby-Sperre, Herunterfahren oder Energiesparmodus.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateSet('Menue', 'Herunterfahren', 'Energiesparen', 'Nichts')]
    [string]$Aktion = 'Menue',
    [ValidateSet('Steam', 'Epic', 'GOG', 'Ubisoft', 'EA', 'Xbox')]
    [string[]]$Launcher = @('Steam', 'Epic', 'GOG', 'Ubisoft', 'EA', 'Xbox'),
    [ValidateRange(1, 3600)][int]$IntervallSekunden = 15,
    [ValidateRange(0, 3600)][int]$RuheSekunden = 90,
    [ValidateRange(1, 7200)][int]$LeerlaufSekunden = 600,
    [ValidateRange(1, 100000)][int]$SchwelleKBs = 200,
    [ValidateRange(1, 100000)][int]$SchwelleGogKBs = 1000,
    [ValidateRange(0, 3600)][int]$CountdownSekunden = 60,
    [string]$EnergieplanDanach,
    [ValidateRange(0, 720)][int]$MaxWarteStunden = 6,
    [switch]$Erzwingen,
    [string]$SteamPfad,
    [string[]]$SpieleOrdner = @(),
    [switch]$NeuSuchen,
    [switch]$NetzwerkErlauben,
    [switch]$CacheLoeschen
)

$ErrorActionPreference = 'Stop'
$Version = '2026-12-29.7'

$PlanDownload = 'a1841308-3541-4fab-bc81-f71556f20b4a'  # Energiesparmodus

$System32    = [Environment]::SystemDirectory
$DatenOrdner = "$env:LOCALAPPDATA\GameLauncher-DownloadWaechter"
$PlanMerker  = "$DatenOrdner\Energieplan.txt"   # Nur während des Wartens vorhanden

# Bits aus "StateFlags" in den Steam-Manifesten
$BitUpdateNoetig = 2
$BitInstalliert  = 4
$BitPausiert     = 512
$BitsInArbeit    = 256 -bor 1024
$BitsUnfertig    = 2 -bor 32 -bor 128 -bor 256 -bor 1024

# Prozesse, deren Schreibaktivität auf einen Download hinweist
$ClientProzesse = @{
    Epic    = @('EpicGamesLauncher')
    GOG     = @('GalaxyClient', 'GalaxyClientService', 'GalaxyCommunication')
    Ubisoft = @('upc', 'UbisoftConnect', 'Uplay')
    EA      = @('EADesktop', 'EABackgroundService')
    Xbox    = @('GamingServices', 'GamingServicesNet', 'XboxPcApp', 'XboxPcAppFT')
}

# Läuft keiner dieser Prozesse mehr, ist Ruhe kein Zeichen für einen fertigen Download
$HauptProzesse = @{
    Epic = @('EpicGamesLauncher'); GOG = @('GalaxyClient'); Ubisoft = @('upc', 'UbisoftConnect', 'Uplay')
    EA = @('EADesktop'); Xbox = @('GamingServices', 'GamingServicesNet', 'XboxPcApp', 'XboxPcAppFT')
}

$script:LetzteBytes      = @{}     # Prozess -> geschriebene Bytes
$script:LetzteMessung    = $null
$script:LetzteAktivitaet = @{}     # Client -> Zeitpunkt
$script:Rate             = @{}     # Client -> Bytes pro Sekunde
$script:Merkmale         = @{}     # Auftrag -> Stand der unfertigen Dateien
$script:Ignoriert        = @{}     # Beim Start schon pausierte Aufträge
$script:Geprueft         = @{}     # Clients, deren Dateien schon einmal geprüft wurden
$script:ProzessLaeuft    = @{}     # Client -> irgendein Prozess des Clients läuft
$script:MessDauer        = 0       # Sekunden zwischen den letzten beiden Messungen
$script:StartGeprueft    = $false  # Einmal über ein volles Intervall gemessen
$script:NichtLesbar      = @{}     # Clients, deren Abfrage gerade fehlschlägt
$script:ClientLaeuft     = @{}     # Client -> Hauptprozess läuft
$script:Offline          = $false
$script:XboxVersion      = @{}     # Paket -> Version beim ersten Auftauchen
$script:Gemeldet         = @{}     # Schon gemeldete Netzwerkpfade
$script:Bibliotheken     = $null   # EA- und Ubisoft-Ordner, einmal beim Start gesucht

# Dieselbe Klasse wie in der App
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DownloadWaechter
{
    // Steam aktualisiert BytesDownloaded im Manifest nicht während des Downloads. Dazwischen wird
    // der Stand geschätzt: beim ersten Blick aus den Raten in content_log.txt, danach aus den
    // Bytes, die steam.exe schreibt. Dient nur der Anzeige, nicht der Erkennung.
    public class SteamFortschritt
    {
        class Lauf { public string Id; public double Start, Bytes; public DateTime Zuletzt; }
        class Stand { public string Merkmal; public double Basis, Geschrieben, LogStart, Wert; }

        const double MinRate = 50 * 1024;        // Darunter ist es Grundrauschen des Clients
        const long MaxAnfang = 4 * 1024 * 1024;  // So viel vom Ende des Protokolls beim ersten Lesen

        readonly List<Lauf> laeufe = new List<Lauf>();
        readonly Dictionary<string, Stand> staende = new Dictionary<string, Stand>();
        string prozess, logDatei;
        double zaehler, zuwachs;
        DateTime letzterTakt;
        long position = -1;

        static readonly Regex Zeile = new Regex(@"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] (.*)$");
        static readonly Regex Beginn = new Regex(@"^AppID (\d+) update started : download (\d+)/\d+");
        static readonly Regex Schluss = new Regex(@"^AppID (\d+) (?:update canceled|scheduler finished)");
        static readonly Regex Tempo = new Regex(@"^Current download rate: ([\d.]+) Mbps");

        // Einmal je Prüfung aufrufen. kennung = PID und Startzeit von steam.exe, bytes = Schreibzähler
        public void Takt(string protokoll, string kennung, double bytes, DateTime jetzt)
        {
            double sekunden = (jetzt - letzterTakt).TotalSeconds;
            zuwachs = kennung != null && kennung == prozess && bytes > zaehler ? bytes - zaehler : 0;
            if (sekunden <= 0 || zuwachs / sekunden < MinRate) zuwachs = 0;
            prozess = kennung; zaehler = bytes; letzterTakt = jetzt;
            try { LiesProtokoll(protokoll); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        void LiesProtokoll(string datei)
        {
            if (datei != logDatei) { logDatei = datei; position = -1; laeufe.Clear(); }
            if (datei == null || !File.Exists(datei)) return;
            using (var s = new FileStream(datei, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (position < 0) position = Math.Max(0, s.Length - MaxAnfang);
                if (s.Length < position) position = 0;       // Steam hat ein neues Protokoll begonnen
                s.Position = position;
                var puffer = new byte[(int)Math.Min(s.Length - position, MaxAnfang)];
                int n = 0, k;
                while (n < puffer.Length && (k = s.Read(puffer, n, puffer.Length - n)) > 0) n += k;
                // Eine halb geschriebene letzte Zeile kommt beim nächsten Mal dran
                while (n > 0 && puffer[n - 1] != 10) n--;
                position += n;
                foreach (string z in Encoding.UTF8.GetString(puffer, 0, n).Split('\n')) Werte(z.TrimEnd('\r'));
            }
        }

        void Werte(string zeile)
        {
            Match m = Zeile.Match(zeile), t;
            DateTime zeit;
            if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out zeit)) return;
            string text = m.Groups[2].Value;
            if (text.StartsWith("Client version:", StringComparison.Ordinal)) laeufe.Clear();
            else if ((t = Beginn.Match(text)).Success)
            {
                string id = t.Groups[1].Value;
                laeufe.RemoveAll(l => l.Id == id);
                laeufe.Add(new Lauf { Id = id, Start = double.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture), Zuletzt = zeit });
                Stand alt;
                if (staende.TryGetValue(id, out alt)) { alt.Basis = alt.Wert; alt.Geschrieben = 0; alt.LogStart = 0; }
            }
            else if ((t = Schluss.Match(text)).Success) { string id = t.Groups[1].Value; laeufe.RemoveAll(l => l.Id == id); }
            else if ((t = Tempo.Match(text)).Success && laeufe.Count > 0)
            {
                double rate;
                if (!double.TryParse(t.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out rate)) return;
                // Steam meldet die Rate etwa einmal pro Minute
                var l = laeufe[laeufe.Count - 1];
                double dauer = Math.Max(0, Math.Min(120, (zeit - l.Zuletzt).TotalSeconds));
                l.Bytes += rate * 1e6 / 8 * dauer;
                foreach (var x in laeufe) x.Zuletzt = zeit;
            }
        }

        // Geschätzter Stand in Bytes. einzige = kein anderer Steam-Download ist aktiv
        public long Schaetze(string id, bool einzige, long gesamt, long geladen, long zuSchreiben, long geschrieben)
        {
            if (gesamt <= 0 || geladen >= gesamt) return geladen;
            // Entpackt wird mehr geschrieben als geladen
            double anteil = zuSchreiben > geschrieben ? Math.Min(2, (double)(gesamt - geladen) / (zuSchreiben - geschrieben)) : 1;
            Lauf lauf = laeufe.Find(l => l.Id == id);
            bool laedt = laeufe.Count > 0 && lauf != null ? laeufe[laeufe.Count - 1] == lauf : einzige;

            string merkmal = geladen + "/" + gesamt;
            Stand s;
            if (!staende.TryGetValue(id, out s))
            {
                s = new Stand { Merkmal = merkmal, Basis = geladen };
                if (lauf != null)
                {
                    // Mehr als Steam seit dem Start geschrieben hat, kann nicht geladen sein
                    s.Basis = Math.Max(geladen, lauf.Start + Math.Min(lauf.Bytes, zaehler * anteil));
                    s.LogStart = lauf.Bytes;
                }
                s.Wert = s.Basis;
                staende[id] = s;
            }
            else if (s.Merkmal != merkmal)
            {
                // Steam hat einen echten Stand gespeichert
                s.Merkmal = merkmal; s.Basis = s.Wert = geladen; s.Geschrieben = 0; s.LogStart = lauf != null ? lauf.Bytes : 0;
            }
            else if (laedt)
            {
                s.Geschrieben += zuwachs * anteil;
                double log = lauf != null ? lauf.Bytes - s.LogStart : 0;
                // Das Protokoll hilft nur aus, wenn der Schreibzähler nichts hergibt
                s.Wert = Math.Max(s.Wert, s.Basis + (s.Geschrieben < log * 0.1 ? log : s.Geschrieben));
            }
            // Fertig ist der Download erst, wenn Steam es meldet
            s.Wert = Math.Max(geladen, Math.Min(s.Wert, gesamt * 0.99));
            return (long)s.Wert;
        }

        public void Vergiss(string id) { staende.Remove(id); }
    }
}
'@
$script:Fortschritt = New-Object DownloadWaechter.SteamFortschritt

Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DownloadWaechter {
    public static class Power {
        [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint SetThreadExecutionState(uint esFlags);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool GetPwrCapabilities(byte[] caps);
    }

    public static class Suche {
        static readonly HashSet<string> Auslassen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "Windows.old", "Users", "ProgramData", "Recovery", "PerfLogs", "System Volume Information",
            "Common Files", "Windows Kits", "Microsoft Office", "Microsoft Visual Studio", "dotnet",
            "steamapps", "WindowsApps", "XboxGames", "node_modules", ".git"
        };

        static bool Ueberspringen(FileSystemInfo d) {
            return d.Name[0] == '$' || Auslassen.Contains(d.Name) || (d.Attributes & FileAttributes.ReparsePoint) != 0;
        }

        // Ein Thread je Laufwerk. Ergebnis: "EA|Pfad" oder "Ubisoft|Pfad"
        public static string[] Spiele(string[] wurzeln, int maxTiefe) {
            var treffer = new List<string>();
            var threads = new List<Thread>();
            foreach (string wurzel in wurzeln) {
                string w = wurzel;
                var th = new Thread(delegate() { Ordner(new DirectoryInfo(w), 0, maxTiefe, treffer); });
                th.IsBackground = true;
                th.Start();
                threads.Add(th);
            }
            foreach (Thread th in threads) th.Join();
            return treffer.ToArray();
        }

        static void Ordner(DirectoryInfo ordner, int tiefe, int maxTiefe, List<string> treffer) {
            string p = ordner.FullName, art = null;
            var kinder = new List<DirectoryInfo>();
            if (tiefe == maxTiefe) {
                // Unterste Ebene: nur nach den Merkmalen fragen, nicht alles auflisten
                if (Directory.Exists(Path.Combine(p, "__Installer"))) art = "EA";
                if (File.Exists(Path.Combine(p, "uplay_install.state")) || File.Exists(Path.Combine(p, "uplay_install.manifest")) ||
                    Directory.Exists(Path.Combine(p, "uplay_download"))) art = "Ubisoft";
            } else {
                try {
                    foreach (FileSystemInfo e in ordner.EnumerateFileSystemInfos()) {
                        string n = e.Name.ToLowerInvariant();
                        if (n == "uplay_install.state" || n == "uplay_install.manifest" || n == "uplay_download") art = "Ubisoft";
                        else if (n == "__installer" && art == null) art = "EA";
                        var d = e as DirectoryInfo;
                        if (d != null && !Ueberspringen(d)) kinder.Add(d);
                    }
                } catch (Exception) { }
            }
            if (art != null && tiefe > 0) { lock (treffer) treffer.Add(art + "|" + p); return; }
            foreach (DirectoryInfo k in kinder) Ordner(k, tiefe + 1, maxTiefe, treffer);
        }

        // Anzahl, Größe und Änderungszeit der Dateien mit dieser Endung; leer, wenn es keine gibt.
        // null: nichts gefunden, aber nicht alles war lesbar
        public static string Stand(string ordner, string endung) {
            long anzahl = 0, bytes = 0, zeit = 0;
            bool fehler = false;
            var offen = new Stack<DirectoryInfo>();
            offen.Push(new DirectoryInfo(ordner));
            while (offen.Count > 0) {
                try {
                    foreach (FileSystemInfo e in offen.Pop().EnumerateFileSystemInfos()) {
                        var d = e as DirectoryInfo;
                        if (d != null) {
                            // Im Spiel selbst alles prüfen, nur fremde Bibliotheken und Verknüpfungen nicht
                            string n = d.Name.ToLowerInvariant();
                            if (n != "steamapps" && n != "windowsapps" && n != "xboxgames" && (d.Attributes & FileAttributes.ReparsePoint) == 0) offen.Push(d);
                            continue;
                        }
                        if (!e.Name.EndsWith(endung, StringComparison.OrdinalIgnoreCase)) continue;
                        anzahl++;
                        try {
                            bytes += ((FileInfo)e).Length;
                            zeit = Math.Max(zeit, e.LastWriteTimeUtc.Ticks);
                        } catch (IOException) { }
                    }
                }
                catch (DirectoryNotFoundException) { }   // Ordner gibt es nicht (mehr)
                catch (Exception) { fehler = true; }
            }
            if (anzahl == 0 && fehler) return null;
            return anzahl == 0 ? "" : anzahl + "/" + bytes + "/" + zeit;
        }
    }
}
"@
function Test-Energiesparen {
    $caps = New-Object byte[] 256
    if (-not [DownloadWaechter.Power]::GetPwrCapabilities($caps)) { return $false }
    # Bytes 3-5: S1 bis S3, Byte 20: Modern Standby
    return [bool]($caps[3] -or $caps[4] -or $caps[5] -or $caps[20])
}

# Alle Energiepläne; leer, wenn powercfg nicht antwortet
function Get-Energieplaene {
    try { $zeilen = @(& "$System32\powercfg.exe" /L) } catch { return }
    foreach ($z in $zeilen) {
        if ($z -match '([0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\s+\((.+)\)\s*(\*?)\s*$') {
            [pscustomobject]@{ Guid = $Matches[1].ToLower(); Name = $Matches[2]; Aktiv = $Matches[3] -eq '*' }
        }
    }
}

# Meldet $true, wenn der Plan umgeschaltet wurde
function Set-Energieplan($Plan) {
    if (-not $PSCmdlet.ShouldProcess($Plan.Name, "powercfg /S $($Plan.Guid)")) { return $false }
    & "$System32\powercfg.exe" /S $Plan.Guid | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Energieplan '$($Plan.Name)' konnte nicht aktiviert werden (vorhandene Pläne: powercfg /L)."
        return $false
    }
    Write-Host "Energieplan aktiv: $($Plan.Name)"
    return $true
}

# Wurde ein früherer Lauf hart beendet (Fenster geschlossen, Absturz), dessen Plan zurückholen
function Restore-Energieplan {
    if (-not (Test-Path -LiteralPath $PlanMerker)) { return }
    $guid, $prozess = "$(Get-Content -LiteralPath $PlanMerker -Raw)".Trim() -split ' '
    if ($prozess -ne "$PID" -and (Get-Process -Id ([int]($prozess -as [int])) -ErrorAction SilentlyContinue | Where-Object { $_.Name -in 'powershell', 'pwsh', 'powershell_ise' })) { return }
    $plaene = @(Get-Energieplaene)
    $alt = $plaene | Where-Object { $_.Guid -eq $guid } | Select-Object -First 1
    if ($alt -and ($plaene | Where-Object { $_.Aktiv -and $_.Guid -eq $PlanDownload })) {
        Write-Host 'Der letzte Lauf wurde nicht sauber beendet, stelle den Energieplan wieder her.' -ForegroundColor Yellow
        if (-not (Set-Energieplan $alt)) { return }
    }
    Remove-Item -LiteralPath $PlanMerker -ErrorAction SilentlyContinue
}

function Read-Energieplan([object[]]$Plaene) {
    $vorher = $Plaene | Where-Object { $_.Aktiv } | Select-Object -First 1
    if (-not $vorher -or $Plaene.Count -lt 2) { return $vorher }
    $liste = @($vorher) + @($Plaene | Where-Object { -not $_.Aktiv })
    Write-Host "`nWelcher Energieplan soll am Ende gelten?"
    for ($i = 0; $i -lt $liste.Count; $i++) {
        Write-Host ('  [{0}] {1}{2}' -f ($i + 1), $liste[$i].Name, $(if ($i -eq 0) { ' (wie bisher)' }))
    }
    do {
        $wahl = (Read-Host 'Auswahl (Eingabetaste = 1)').Trim()
        if (-not $wahl) { $wahl = '1' }
        $nr = $wahl -as [int]
    } until ($nr -ge 1 -and $nr -le $liste.Count)
    $liste[$nr - 1]
}

# --- Pfade und Ausgabe -----------------------------------------------------

# Pfade aus Dateien und Registry nur auf lokalen Laufwerken benutzen. Schon die Prüfung,
# ob ein Netzwerkpfad existiert, kann eine Anmeldung am fremden Server auslösen.
function Test-LokalerPfad([string]$Pfad) {
    if (-not $Pfad) { return $false }
    if ($NetzwerkErlauben) { return $true }
    if ($Pfad -match '^[A-Za-z]:([\\/]|$)') {
        try { if (([IO.DriveInfo]$Pfad.Substring(0, 1)).DriveType -in 'Fixed', 'Removable') { return $true } } catch { }
    }
    if (-not $script:Gemeldet.ContainsKey($Pfad)) {
        $script:Gemeldet[$Pfad] = $true
        Write-Warning "Übersprungen, kein lokaler Pfad: $($Pfad -replace '\p{C}') (zulassen: -NetzwerkErlauben)"
    }
    return $false
}

function Test-Internet {
    # Fragt nur den Status ab, den Windows schon kennt; sendet selbst nichts
    try { return [bool]([Activator]::CreateInstance([Type]::GetTypeFromCLSID([guid]'DCB00C01-570F-4A9B-8D69-199FDBA5723B')).IsConnectedToInternet) }
    catch { return $true }
}

function Test-Konsole {
    try { [void][Console]::KeyAvailable; return -not [Console]::IsInputRedirected } catch { return $false }
}

function New-Auftrag($Client, $Id, $Name, $Status, [int64]$Gesamt = 0, [int64]$Geladen = 0, $Pfad = $null) {
    [pscustomobject]@{
        Schluessel = "$Client|$Id"; Client = $Client; Name = "$Name" -replace '\p{C}'; Status = $Status
        Gesamt = $Gesamt; Geladen = $Geladen; Pfad = $Pfad; Geschaetzt = $false
    }
}

# --- Steam -----------------------------------------------------------------

function Get-SteamPfad {
    $kandidaten = @(
        (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
        (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -ErrorAction SilentlyContinue).InstallPath
    )
    if ($SteamPfad) { $kandidaten = @($SteamPfad) }
    foreach ($k in $kandidaten) {
        if ($k -and ($SteamPfad -or (Test-LokalerPfad $k)) -and (Test-Path -LiteralPath "$k\steamapps")) {
            return (Get-Item -LiteralPath $k).FullName
        }
    }
    if ($SteamPfad) { throw "Kein Steam-Ordner: $SteamPfad" }
}

function Get-Bibliotheken([string]$Steam) {
    $pfade = @($Steam)
    $vdf = "$Steam\steamapps\libraryfolders.vdf"
    if (Test-Path -LiteralPath $vdf) {
        $text = Get-Content -LiteralPath $vdf -Raw -Encoding UTF8
        foreach ($m in [regex]::Matches($text, '"path"\s+"([^"]+)"')) {
            $p = $m.Groups[1].Value.Replace('\\', '\')
            if ($p.TrimEnd('\') -eq $Steam.TrimEnd('\') -or (Test-LokalerPfad $p)) { $pfade += $p }
        }
    }
    $pfade | ForEach-Object { $_.TrimEnd('\') } | Sort-Object -Unique |
        Where-Object { Test-Path -LiteralPath "$_\steamapps" }
}

function Read-Manifest([string]$Pfad, [bool]$SteamLaeuft) {
    try { $text = Get-Content -LiteralPath $Pfad -Raw -Encoding UTF8 } catch { return }
    $w = @{}
    foreach ($feld in 'appid', 'name', 'StateFlags', 'BytesToDownload', 'BytesDownloaded', 'BytesToStage', 'BytesStaged') {
        $m = [regex]::Match("$text", '(?m)^\s*"' + $feld + '"\s+"([^"]*)"')
        if ($m.Success) { $w[$feld] = $m.Groups[1].Value }
    }
    # Steam schreibt die Datei evtl. gerade: beim nächsten Durchlauf erneut lesen
    if (-not $w['appid'] -or $w['StateFlags'] -notmatch '^\d{1,18}$') { return }
    foreach ($feld in 'BytesToDownload', 'BytesDownloaded', 'BytesToStage', 'BytesStaged') { if ($w[$feld] -notmatch '^\d{1,18}$') { $w[$feld] = 0 } }

    $flags = [int64]$w['StateFlags']
    $inArbeit = ($flags -band $BitsInArbeit) -or
                (($flags -band $BitUpdateNoetig) -and -not ($flags -band $BitInstalliert))
    $status = if (($flags -band $BitInstalliert) -and -not ($flags -band $BitsUnfertig)) { 'Fertig' }
              elseif ($inArbeit -and ($flags -band $BitPausiert)) { 'Pausiert' }
              elseif ($inArbeit -and -not $SteamLaeuft) { 'Steam läuft nicht' }
              elseif ($inArbeit) { 'Aktiv' }
              elseif ($flags -band $BitUpdateNoetig) { 'Geplant' }
              else { 'Sonstiges' }
    $name = if ($w['name']) { $w['name'] } else { "App $($w['appid'])" }
    New-Auftrag 'Steam' $w['appid'] $name $status $w['BytesToDownload'] $w['BytesDownloaded'] $Pfad |
        Add-Member -PassThru -NotePropertyMembers @{ Id = $w['appid']; ZuSchreiben = [int64]$w['BytesToStage']; Geschrieben = [int64]$w['BytesStaged'] }
}

function Get-SteamAuftraege {
    if (-not $steam) { return }
    $laeuft = [bool](Get-Process -Name steam -ErrorAction SilentlyContinue)
    $liste = @(foreach ($b in Get-Bibliotheken $steam) {
        Get-ChildItem -LiteralPath "$b\steamapps" -Filter 'appmanifest_*.acf' -File -ErrorAction SilentlyContinue |
            ForEach-Object { Read-Manifest $_.FullName $laeuft }
    })
    # Nur Anzeige: Ein Fehler hier darf die Erkennung nicht stören
    try { Update-SteamFortschritt $liste } catch { Write-Verbose "Fortschritt nicht geschätzt: $_" }
    $liste
}

# Schätzt den Fortschritt zwischen zwei Ständen im Manifest
function Update-SteamFortschritt([object[]]$Liste) {
    foreach ($a in $Liste | Where-Object { $_.Status -eq 'Fertig' }) { $script:Fortschritt.Vergiss($a.Id) }
    $aktive = @($Liste | Where-Object { $_.Status -eq 'Aktiv' })
    if (-not $aktive.Count) { return }
    $p = Get-CimInstance Win32_Process -Filter "Name='steam.exe'" -Property ProcessId, CreationDate, WriteTransferCount | Select-Object -First 1
    $kennung = if ($p) { "$($p.ProcessId)|$($p.CreationDate)" } else { [NullString]::Value }
    $script:Fortschritt.Takt("$steam\logs\content_log.txt", $kennung, [double]$p.WriteTransferCount, (Get-Date))
    foreach ($a in $aktive) {
        $stand = $script:Fortschritt.Schaetze($a.Id, $aktive.Count -eq 1, $a.Gesamt, $a.Geladen, $a.ZuSchreiben, $a.Geschrieben)
        $a.Geschaetzt = $stand -ne $a.Geladen
        $a.Geladen = $stand
    }
}

# --- Xbox-App / Microsoft Store --------------------------------------------

# Store-Schnittstelle und Appx-Modul gibt es nur in Windows PowerShell 5.1.
# Unter PowerShell 7 läuft der Block deshalb in einem kurzen Hintergrundprozess.
function Invoke-WindowsPowerShell([scriptblock]$Block, [object[]]$Argumente = @()) {
    if ($PSVersionTable.PSEdition -ne 'Core') { return & $Block @Argumente }
    $exe = "$System32\WindowsPowerShell\v1.0\powershell.exe"
    $ausgabe = @(& $exe -NoProfile -NonInteractive -Command $Block -args $Argumente 2>&1)
    $code = $LASTEXITCODE
    $fehler = @($ausgabe | Where-Object { $_ -is [Management.Automation.ErrorRecord] })
    if ($code -ne 0 -or $fehler.Count) { throw "Windows PowerShell 5.1: $(if ($fehler.Count) { $fehler[0] } else { "Exitcode $code" })" }
    $ausgabe
}

function Get-XboxAuftraege {
    $eintraege = Invoke-WindowsPowerShell {
        $ErrorActionPreference = 'Stop'
        $null = [Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallManager, Windows.ApplicationModel.Store.Preview, ContentType = WindowsRuntime]
        $manager = New-Object Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallManager
        foreach ($e in @($manager.AppInstallItems)) {
            $s = $e.GetCurrentStatus()
            [pscustomobject]@{
                Id = $(if ($e.PackageFamilyName) { $e.PackageFamilyName } else { $e.ProductId })
                Zustand = "$($s.InstallState)"
                Version = "$(if ($e.PackageFamilyName) { (Get-AppxPackage -Name ($e.PackageFamilyName -replace '_[^_]+$')).Version })"
                Gesamt = [int64]$s.DownloadSizeInBytes; Geladen = [int64]$s.BytesDownloaded
            }
        }
    }
    foreach ($e in $eintraege) {
        $name = $e.Id -replace '_[^_]+$'
        if (-not $script:XboxVersion.ContainsKey($name)) { $script:XboxVersion[$name] = $e.Version }
        $status = switch -Wildcard ($e.Zustand) {
            'Completed' { 'Fertig' }
            'Canceled'  { 'Abgebrochen' }
            'Error'     { 'Fehler' }
            'Paused*'   { 'Pausiert' }
            default     { 'Aktiv' }
        }
        New-Auftrag 'Xbox' $e.Id $name $status $e.Gesamt $e.Geladen
    }
}
# --- Aktivität der Clients -------------------------------------------------

# Mindestrate des Clients in Bytes pro Sekunde
function Get-Schwelle([string]$Client) { 1KB * $(if ($Client -eq 'GOG') { $SchwelleGogKBs } else { $SchwelleKBs }) }

# Liest die Schreibzähler. Summe = geschriebene Bytes je Client seit der letzten Messung
function Get-Messung {
    $m = @{ Zeit = Get-Date; Bytes = @{}; Summe = @{}; Haupt = @{}; Laeuft = @{} }
    $prozesse = @(Get-CimInstance Win32_Process -Property Name, ProcessId, CreationDate, WriteTransferCount)
    # Bei offener Xbox-App kann auch die Windows-Übermittlungsoptimierung das Spiel laden
    $doPid = if ('Xbox' -in $Launcher -and ($prozesse.Name -like 'XboxPcApp*')) {
        (Get-CimInstance Win32_Service -Filter "Name='DoSvc'" -Property ProcessId).ProcessId
    }
    foreach ($client in $Launcher | Where-Object { $ClientProzesse.ContainsKey($_) }) {
        $summe = 0
        $m.Haupt[$client] = $false; $m.Laeuft[$client] = $false
        foreach ($p in $prozesse) {
            $name = $p.Name -replace '\.exe$'
            if ($name -in $HauptProzesse[$client]) { $m.Haupt[$client] = $true }
            if ($name -in $ClientProzesse[$client]) { $m.Laeuft[$client] = $true }
            elseif (-not ($client -eq 'Xbox' -and $doPid -and $p.ProcessId -eq $doPid)) { continue }
            $id = "$($p.ProcessId)|$($p.CreationDate)"
            $m.Bytes[$id] = [double]$p.WriteTransferCount
            if ($script:LetzteBytes.ContainsKey($id)) { $summe += $m.Bytes[$id] - $script:LetzteBytes[$id] }
        }
        $m.Summe[$client] = $summe
    }
    $m
}

function Update-Aktivitaet {
    if (-not @($Launcher | Where-Object { $ClientProzesse.ContainsKey($_) }).Count) { return }
    $m = Get-Messung
    $jetzt = $m.Zeit
    $sekunden = if ($script:LetzteMessung) { ($jetzt - $script:LetzteMessung).TotalSeconds } else { 0 }
    # Beim Start ist die Messzeit oft kürzer. Dann muss trotzdem die Menge eines vollen
    # Intervalls zusammenkommen, damit eine kurze Schreibspitze nicht als Download gilt.
    $fenster = if ($script:StartGeprueft) { $sekunden } else { [math]::Max($sekunden, $IntervallSekunden) }
    foreach ($client in $m.Summe.Keys) {
        $script:ClientLaeuft[$client]  = $m.Haupt[$client]
        $script:ProzessLaeuft[$client] = $m.Laeuft[$client]
        $script:Rate[$client] = if ($sekunden -gt 0) { $m.Summe[$client] / $sekunden } else { 0 }
        if ($sekunden -gt 0 -and $m.Summe[$client] -ge (Get-Schwelle $client) * $fenster) { $script:LetzteAktivitaet[$client] = $jetzt }
    }
    $script:MessDauer = $sekunden
    # Ohne Internet ist Ruhe kein Zeichen für einen fertigen Download: Wartezeit anhalten
    $script:Offline = $script:LetzteAktivitaet.Count -gt 0 -and -not (Test-Internet)
    if ($script:Offline) {
        foreach ($c in @($script:LetzteAktivitaet.Keys)) {
            if ($script:Rate[$c] -lt (Get-Schwelle $c) -and (Test-KuerzlichAktiv $c $sekunden)) {
                $script:LetzteAktivitaet[$c] = $script:LetzteAktivitaet[$c].AddSeconds($sekunden)
            }
        }
    }
    $script:LetzteBytes = $m.Bytes
    $script:LetzteMessung = $jetzt
}

# Wartet beim Start, bis ein Client genug für einen Download geschrieben hat,
# höchstens ein Intervall lang
function Wait-Startmessung {
    if (-not $script:LetzteMessung) { Start-Sleep -Seconds $IntervallSekunden; return }
    $ende = $script:LetzteMessung.AddSeconds($IntervallSekunden)
    $anzeigen = try { -not [Console]::IsOutputRedirected } catch { $false }
    while (($rest = ($ende - (Get-Date)).TotalSeconds) -gt 0) {
        if ($anzeigen) { Write-Host ("`rMesse Schreibaktivität, noch höchstens {0} Sekunden   " -f [math]::Ceiling($rest)) -NoNewline -ForegroundColor DarkGray }
        Start-Sleep -Milliseconds ([math]::Max(1, [math]::Min(1000, $rest * 1000)))
        try { $m = Get-Messung } catch { continue }
        if (@($m.Summe.Keys | Where-Object { $m.Summe[$_] -ge (Get-Schwelle $_) * $IntervallSekunden }).Count) { break }
    }
    if ($anzeigen) { Write-Host ("`r" + ' ' * 60 + "`r") -NoNewline }
}

# Ohne laufenden Client lädt nichts, dann die Spieleordner nicht durchsuchen.
# Einmal geprüfte Clients bleiben dabei, auch wenn sie später beendet werden.
function Test-OrdnerPruefen([string]$Client) {
    $script:Geprueft.ContainsKey($Client) -or $script:ProzessLaeuft[$Client] -or $script:NichtLesbar.ContainsKey('Aktivitaet')
}

function Test-KuerzlichAktiv([string]$Client, [double]$Zuschlag = 0) {
    $script:LetzteAktivitaet.ContainsKey($Client) -and
        ((Get-Date) - $script:LetzteAktivitaet[$Client]).TotalSeconds -lt ($LeerlaufSekunden + $Zuschlag)
}

function Get-AktivitaetsAuftrag([string]$Client) {
    if (-not $script:LetzteAktivitaet.ContainsKey($Client)) { return }
    if (Test-KuerzlichAktiv $Client) {
        if ($script:Offline -and $script:Rate[$Client] -lt (Get-Schwelle $Client)) {
            New-Auftrag $Client '*' 'Client schreibt keine Daten' 'keine Internetverbindung'
        } else {
            New-Auftrag $Client '*' ('Client schreibt Daten, {0:N1} MB/s' -f ($script:Rate[$Client] / 1MB)) 'Aktiv'
        }
    } elseif ($script:ClientLaeuft[$Client]) {
        New-Auftrag $Client '*' "Client schreibt seit $([math]::Round($LeerlaufSekunden / 60, 1)) Minuten keine Daten mehr" 'Fertig'
    }
    # Client beendet: kein Auftrag, gilt damit nicht als Erfolg
}

# Unterscheidet laufende Downloads von liegen gebliebenen Dateien
function Resolve-Unfertig([string]$Client, [object[]]$Unfertig) {
    foreach ($u in $Unfertig) {
        $key = "$Client|$($u.Id)"
        $alt = $script:Merkmale[$key]
        $geaendert = if ($alt) { $alt.Geaendert } else { [datetime]::MinValue }
        # Gewachsen oder seit der ersten Prüfung dieses Clients neu hinzugekommen
        if (($alt -and $alt.Stand -ne $u.Stand) -or (-not $alt -and $script:Geprueft.ContainsKey($Client))) { $geaendert = Get-Date }
        $script:Merkmale[$key] = @{ Stand = $u.Stand; Geaendert = $geaendert }

        $aktiv = ((Get-Date) - $geaendert).TotalSeconds -lt $LeerlaufSekunden -or
                 ($Unfertig.Count -eq 1 -and -not $script:Ignoriert.ContainsKey($key) -and (Test-KuerzlichAktiv $Client))
        New-Auftrag $Client $u.Id $u.Name $(if ($aktiv) { 'Aktiv' } else { 'Pausiert' }) 0 0 $u.Pfad
    }
}

function Get-EpicAuftraege {
    $basis = "$env:ProgramData\Epic\EpicGamesLauncher\Data\Manifests"
    $unfertig = @{}; $fertigeSpiele = @{}; $defekt = @()
    foreach ($ordner in $basis, "$basis\Pending") {
        if (-not (Test-Path -LiteralPath $ordner)) { continue }
        foreach ($datei in Get-ChildItem -LiteralPath $ordner -Filter '*.item' -File) {
            try { $j = Get-Content -LiteralPath $datei.FullName -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $defekt += $datei.Name; continue }
            if (-not $j.AppName) { continue }
            $name = if ($j.DisplayName) { $j.DisplayName } else { $j.AppName }
            if ($j.bIsIncompleteInstall) {
                $stand = if ($j.InstallLocation -and (Test-LokalerPfad $j.InstallLocation)) { [DownloadWaechter.Suche]::Stand("$($j.InstallLocation)\.egstore", '') } else { '' }
                $unfertig[$j.AppName] = @{ Id = $j.AppName; Name = $name; Stand = "$stand" }
            } else {
                $fertigeSpiele[$j.AppName] = $name
            }
        }
    }
    Resolve-Unfertig 'Epic' @($unfertig.Values)
    foreach ($id in $fertigeSpiele.Keys) {
        if (-not $unfertig.ContainsKey($id)) { New-Auftrag 'Epic' $id $fertigeSpiele[$id] 'Fertig' }
    }
    # Verschwundene Epic-Downloads gelten dann als "nicht lesbar" statt als abgebrochen
    if ($defekt.Count) { $script:NichtLesbar['Epic'] = "Datei nicht lesbar: $($defekt -join ', ')" }
}

function Get-OrdnerAuftraege([string]$Client, [string[]]$Spiele, [scriptblock]$Pruefung) {
    $unfertig = @()
    foreach ($spiel in $Spiele | Sort-Object -Unique) {
        $stand = & $Pruefung $spiel
        $name = Split-Path $spiel -Leaf
        if ($null -eq $stand) { New-Auftrag $Client $spiel $name 'gerade nicht lesbar' 0 0 $spiel }
        elseif ($stand) { $unfertig += @{ Id = $spiel; Name = $name; Stand = $stand; Pfad = $spiel } }
        else { New-Auftrag $Client $spiel $name 'Fertig' 0 0 $spiel }
    }
    Resolve-Unfertig $Client $unfertig
}

function Get-Unterordner([string[]]$Ordner) {
    foreach ($o in $Ordner) {
        if ($o -and (Test-Path -LiteralPath $o)) {
            Get-ChildItem -LiteralPath $o -Directory -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
        }
    }
}

function Get-RegistryPfade([string]$Schluessel, [string]$Wert) {
    Get-ItemProperty $Schluessel -ErrorAction SilentlyContinue | ForEach-Object { $_.$Wert } |
        Where-Object { $_ } | ForEach-Object { $_.Replace('/', '\').TrimEnd('\') } |
        Where-Object { (Test-LokalerPfad $_) -and (Test-Path -LiteralPath $_) }
}

# EA- und Ubisoft-Spiele auf allen festen Laufwerken. Das Ergebnis wird gespeichert,
# damit nicht jeder Start die Laufwerke durchsuchen muss.
function Find-Spiele {
    $laufwerke = @([IO.DriveInfo]::GetDrives() | Where-Object { $_.DriveType -eq 'Fixed' -and $_.IsReady } |
        ForEach-Object { $_.RootDirectory.FullName })
    $kennung = $laufwerke -join ','
    $datei = "$DatenOrdner\Spieleordner.json"
    if (-not $NeuSuchen) {
        try {
            $alt = [IO.File]::ReadAllText($datei) | ConvertFrom-Json
            $alter = (Get-Date) - (Get-Item -LiteralPath $datei).LastWriteTime
            if ($alt.Laufwerke -eq $kennung -and $alter.TotalDays -lt 7) {
                Write-Host 'Spieleordner aus der letzten Suche (neu suchen: -NeuSuchen)' -ForegroundColor DarkGray
                return $alt.Spiele | Where-Object { Test-LokalerPfad ($_ -replace '^(EA|Ubisoft)\|') }
            }
        } catch { }
    }
    # Ohne laufenden Client gibt es dort keinen Download, die Suche lohnt sich nicht
    $prozesse = @('EA', 'Ubisoft' | Where-Object { $_ -in $Launcher } | ForEach-Object { $ClientProzesse[$_] })
    if (-not $NeuSuchen -and -not (Get-Process -Name $prozesse -ErrorAction SilentlyContinue)) { return }

    Write-Host 'Suche Spieleordner auf allen Laufwerken ...'
    $uhr = [Diagnostics.Stopwatch]::StartNew()
    $spiele = [DownloadWaechter.Suche]::Spiele($laufwerke, 4)
    Write-Host ('  {0} Spiele gefunden, {1:N1} Sekunden' -f $spiele.Count, $uhr.Elapsed.TotalSeconds) -ForegroundColor DarkGray
    if ($WhatIfPreference) { return $spiele }
    try {
        [void][IO.Directory]::CreateDirectory($DatenOrdner)
        [IO.File]::WriteAllText($datei, (@{ Laufwerke = $kennung; Spiele = $spiele } | ConvertTo-Json))
    } catch { Write-Warning "Suchergebnis konnte nicht gespeichert werden: $_" }
    $spiele
}
# Liest einen Ordner aus den Einstellungsdateien der Launcher
function Get-KonfigOrdner([string[]]$Dateien, [string]$Muster) {
    foreach ($datei in Get-Item -Path $Dateien -ErrorAction SilentlyContinue) {
        $text = "$(Get-Content -LiteralPath $datei.FullName -Raw -Encoding UTF8)"
        foreach ($m in [regex]::Matches($text, $Muster)) {
            $m.Groups[1].Value.Trim().Trim('"', "'").Replace('/', '\').Replace('\\', '\').TrimEnd('\') |
                Where-Object { Test-LokalerPfad $_ }
        }
    }
}

# Einmal beim Start: Ordner bestimmen, in denen die Spiele eines Clients liegen
function Get-SpieleBibliotheken([string]$Client) {
    if (-not $script:Bibliotheken) {
        $gefunden = @(Find-Spiele)
        $script:Bibliotheken = @{
            EA = @("$env:ProgramFiles\EA Games", "${env:ProgramFiles(x86)}\Origin Games") +
                 @(Get-KonfigOrdner @("$env:LOCALAPPDATA\Electronic Arts\EA Desktop\user_*.ini", "$env:ProgramData\EA Desktop\machine.ini") '(?m)^\s*\w+\.downloadinplacedir\s*=\s*([^\r\n]+)') +
                 @($gefunden -like 'EA|*' | ForEach-Object { Split-Path $_.Substring(3) })
            Ubisoft = @("${env:ProgramFiles(x86)}\Ubisoft\Ubisoft Game Launcher\games") +
                 @(Get-KonfigOrdner @("$env:LOCALAPPDATA\Ubisoft Game Launcher\settings.y*ml") '(?m)^\s*game_installation_path:[ \t]*([^\r\n]+)') +
                 @($gefunden -like 'Ubisoft|*' | ForEach-Object { Split-Path $_.Substring(8) })
        }
        foreach ($c in 'EA', 'Ubisoft' | Where-Object { $_ -in $Launcher }) {
            $script:Bibliotheken[$c] = @($script:Bibliotheken[$c] + $SpieleOrdner | Where-Object { $_ } |
                ForEach-Object { $_.TrimEnd('\') } | Sort-Object -Unique | Where-Object { Test-Path -LiteralPath "$_\" })
            if ($script:Bibliotheken[$c].Count) {
                Write-Host "  ${c}: $($script:Bibliotheken[$c] -join ', ')" -ForegroundColor DarkGray
            }
        }
    }
    $script:Bibliotheken[$Client]
}

# Direkt im Laufwerksstamm oder in "Programme" nur echte Spieleordner nehmen
function Get-Spiele([string]$Client, [string]$Merkmal) {
    foreach ($b in Get-SpieleBibliotheken $Client) {
        $stamm = $b -match '^[A-Za-z]:$' -or $b -in $env:ProgramFiles, ${env:ProgramFiles(x86)}
        Get-Unterordner "$b\" | Where-Object { -not $stamm -or (Test-Path -Path "$([WildcardPattern]::Escape($_))\$Merkmal") }
    }
}

function Get-UbisoftAuftraege {
    $spiele = @(Get-Spiele 'Ubisoft' 'uplay_*') +
              @(Get-RegistryPfade 'HKLM:\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\*' 'InstallDir')
    Get-OrdnerAuftraege 'Ubisoft' $spiele { param($s) [DownloadWaechter.Suche]::Stand("$s\uplay_download", '') }
}

function Get-EaAuftraege {
    $spiele = @(Get-Spiele 'EA' '__Installer') +
              @(Get-RegistryPfade 'HKLM:\SOFTWARE\EA Games\*' 'Install Dir') +
              @(Get-RegistryPfade 'HKLM:\SOFTWARE\WOW6432Node\EA Games\*' 'Install Dir')
    Get-OrdnerAuftraege 'EA' $spiele { param($s) [DownloadWaechter.Suche]::Stand($s, '_DiP_STAGED') }
}

# --- Gemeinsam -------------------------------------------------------------

function Get-Auftraege {
    try { Update-Aktivitaet; $script:NichtLesbar.Remove('Aktivitaet') }
    catch { $script:NichtLesbar['Aktivitaet'] = "$_" }
    foreach ($client in $Launcher | Select-Object -Unique) {
        $script:NichtLesbar.Remove($client)
        try {
            switch ($client) {
                'Steam'   { Get-SteamAuftraege }
                'Xbox'    { Get-XboxAuftraege }
                'Epic'    { Get-EpicAuftraege; $script:Geprueft['Epic'] = $true }
                'Ubisoft' { if (Test-OrdnerPruefen 'Ubisoft') { Get-UbisoftAuftraege; $script:Geprueft['Ubisoft'] = $true } }
                'EA'      { if (Test-OrdnerPruefen 'EA') { Get-EaAuftraege; $script:Geprueft['EA'] = $true } }
            }
        } catch { $script:NichtLesbar[$client] = "$_" }
        if ($ClientProzesse.ContainsKey($client)) { Get-AktivitaetsAuftrag $client }
    }
}

function Format-Auftrag($A) {
    if ($A.Gesamt -gt 0) {
        '{0}: {1}, {5}{2:N1} von {3:N1} GB [{4}]' -f $A.Client, $A.Name, ($A.Geladen / 1GB), ($A.Gesamt / 1GB), $A.Status, $(if ($A.Geschaetzt) { 'ca. ' })
    } else {
        '{0}: {1} [{2}]' -f $A.Client, $A.Name, $A.Status
    }
}

# Was bedeutet es, wenn ein beobachteter Download nicht mehr gemeldet wird?
function Get-StatusVerschwunden($A) {
    if ($script:NichtLesbar.ContainsKey($A.Client)) { return 'gerade nicht lesbar' }
    if ($A.Pfad -and ((Test-Path -LiteralPath $A.Pfad) -or -not (Test-Path -LiteralPath (Split-Path $A.Pfad)))) {
        return 'gerade nicht lesbar'
    }
    if ($A.Client -eq 'Xbox' -and $A.Schluessel -ne 'Xbox|*') {
        # Fertige Einträge verschwinden aus der Warteschlange. Bei Updates war das Paket
        # schon vorher da, dann zählt nur eine neue Version als Erfolg.
        try { $version = "$(Invoke-WindowsPowerShell { param($n) $ErrorActionPreference = 'Stop'; "$((Get-AppxPackage -Name $n).Version)" } $A.Name)" } catch { return 'gerade nicht lesbar' }
        if ($version -and $version -ne $script:XboxVersion[$A.Name]) { return 'Fertig' }
    }
    return 'Abgebrochen'
}

# Was nach einem vollen Messintervall nicht lädt, gilt als pausiert und wird nicht abgewartet
function Complete-Startpruefung([object[]]$Auftraege) {
    $script:StartGeprueft = $true
    foreach ($a in $Auftraege | Where-Object { $_.Status -notin 'Aktiv', 'Fertig', 'Sonstiges', 'Abgebrochen' -and -not $beobachtet.ContainsKey($_.Schluessel) }) {
        $script:Ignoriert[$a.Schluessel] = $true
        Write-Host "Wird nicht abgewartet: $(Format-Auftrag $a)" -ForegroundColor DarkGray
    }
}

# Einmal je Client warnen, wenn nur die Schreibaktivität bekannt ist
function Show-Unsicher([object[]]$Aktive) {
    if ($Aktion -eq 'Nichts') { return }
    $neu = @($Aktive | Where-Object { $_.Schluessel -in 'GOG|*', 'Xbox|*' -and -not $script:Gemeldet.ContainsKey($_.Schluessel) })
    if (-not $neu.Count) { return }
    foreach ($a in $neu) { $script:Gemeldet[$a.Schluessel] = $true }
    Write-Warning "$(@($neu | ForEach-Object { $_.Client }) -join ' und '): Das Skript sieht nur, ob Daten geschrieben werden. Ein pausierter oder hängender Download kann als fertig gelten."
}

# Prüft alles einmal. Liefert die Zeilen der noch offenen Downloads und ob einer davon aktiv ist.
function Update-Beobachtung {
    $jetzt = @{}
    $alle = @(Get-Auftraege)
    foreach ($a in $alle) {
        $jetzt[$a.Schluessel] = $a
        if ($a.Status -eq 'Aktiv') {
            $beobachtet[$a.Schluessel] = $a
            $fertig.Remove($a.Schluessel)
        }
    }
    Show-Unsicher @($alle | Where-Object { $_.Status -eq 'Aktiv' })
    if (-not $script:StartGeprueft -and ($script:MessDauer -ge $IntervallSekunden - 0.5 -or $script:NichtLesbar.ContainsKey('Aktivitaet'))) { Complete-Startpruefung $alle }

    $offen = @(); $laeuft = $false
    foreach ($key in @($beobachtet.Keys | Sort-Object)) {
        $a = $jetzt[$key]
        if (-not $a) {
            # Bereits als fertig gemeldet und nur aus der Liste verschwunden
            if ($fertig.ContainsKey($key)) { continue }
            # Mit einem abgebrochenen Download desselben Clients schon entfernt
            if (-not $beobachtet.ContainsKey($key)) { continue }
            $a = $beobachtet[$key].PSObject.Copy()
            $a.Status = Get-StatusVerschwunden $a
        }
        if ($ClientProzesse.ContainsKey($a.Client) -and $script:NichtLesbar.ContainsKey('Aktivitaet')) {
            $a.Status = 'gerade nicht lesbar'
        }
        if ($a.Status -eq 'Fertig') {
            if (-not $fertig.ContainsKey($key)) {
                $fertig[$key] = $true
                Write-Host ('{0:HH:mm:ss}  Fertig: {1}: {2}' -f (Get-Date), $a.Client, $a.Name) -ForegroundColor Green
            }
        } elseif ($a.Status -eq 'Abgebrochen') {
            $text = if ($key -like '*|[*]') { 'Client beendet, Ergebnis unklar' } else { $a.Name }
            Write-Host ('{0:HH:mm:ss}  Abgebrochen oder entfernt: {1}: {2}' -f (Get-Date), $a.Client, $text) -ForegroundColor Yellow
            $beobachtet.Remove($key)
            $fertig.Remove($key)
            # Die Schreibaktivität gehörte zu diesem Download und zählt nicht als Erfolg
            if (-not @($beobachtet.Keys | Where-Object { $_ -like "$($a.Client)|*" -and $_ -notlike '*|[*]' }).Count) {
                $script:LetzteAktivitaet.Remove($a.Client)
                $beobachtet.Remove("$($a.Client)|*")
                $fertig.Remove("$($a.Client)|*")
            }
        } else {
            $fertig.Remove($key)
            $offen += Format-Auftrag $a
            if ($a.Status -eq 'Aktiv') { $laeuft = $true }
        }
    }
    # Für Steam gibt es keine zweite Prüfung über die Schreibaktivität
    if ($script:NichtLesbar.ContainsKey('Steam')) { $offen += "Steam kann gerade nicht geprüft werden: $($script:NichtLesbar['Steam'])" }
    [pscustomobject]@{ Offen = $offen; Laeuft = $laeuft }
}

# Ergebnis: 'Ok', 'Abbruch' (Taste gedrückt) oder 'Neu' (wieder ein Download offen)
function Wait-Countdown([string]$Text) {
    if ($CountdownSekunden -gt 0) {
        # Alte Tastendrücke verwerfen, damit sie nicht sofort abbrechen
        try { while ([Console]::KeyAvailable) { [void][Console]::ReadKey($true) } }
        catch { if (-not $WhatIfPreference) { Write-Warning 'Die Konsole nimmt keine Tasten an.'; return 'Abbruch' } }
    }
    $naechstePruefung = (Get-Date).AddSeconds($IntervallSekunden)
    for ($i = $CountdownSekunden; $i -gt 0; $i--) {
        Write-Host ("`r{0} in {1} Sekunden. Beliebige Taste bricht ab.   " -f $Text, $i) -NoNewline -ForegroundColor Yellow
        for ($t = 0; $t -lt 10; $t++) {
            try {
                if ([Console]::KeyAvailable) {
                    [void][Console]::ReadKey($true)
                    Write-Host ''
                    return 'Abbruch'
                }
            } catch { if (-not $WhatIfPreference) { Write-Host ''; return 'Abbruch' } }
            Start-Sleep -Milliseconds 100
        }
        if ((Get-Date) -ge $naechstePruefung) {
            if ((Update-Beobachtung).Offen.Count) { Write-Host ''; return 'Neu' }
            $naechstePruefung = (Get-Date).AddSeconds($IntervallSekunden)
        }
    }
    Write-Host ''
    if ((Update-Beobachtung).Offen.Count) { return 'Neu' }
    # Tasten, die während der letzten Prüfung gedrückt wurden
    try { if ($CountdownSekunden -gt 0 -and [Console]::KeyAvailable) { return 'Abbruch' } } catch { }
    return 'Ok'
}

# --- Start -----------------------------------------------------------------

# Module vorab laden, sonst meldet -WhatIf jeden Alias dieser Module
$merkeWhatIf = $WhatIfPreference
$WhatIfPreference = $false
Import-Module CimCmdlets -ErrorAction SilentlyContinue
if ($PSVersionTable.PSEdition -ne 'Core') { Import-Module Appx -ErrorAction SilentlyContinue }
$WhatIfPreference = $merkeWhatIf

if ($CacheLoeschen) {
    $cache = "$DatenOrdner\Spieleordner.json"
    if (-not (Test-Path -LiteralPath $cache)) { Write-Host 'Es ist keine Liste gespeichert.' }
    elseif ($PSCmdlet.ShouldProcess($cache, 'Löschen')) { Remove-Item -LiteralPath $cache; Write-Host "Gelöscht: $cache" }
    return
}

$steam = if ('Steam' -in $Launcher) { Get-SteamPfad }

Write-Host "GameLauncher-DownloadWaechter, Version $Version" -ForegroundColor DarkGray
Restore-Energieplan

# Falsche Angaben sofort melden, nicht erst nach dem Download
$plaene     = @(Get-Energieplaene)
$planVorher = $plaene | Where-Object { $_.Aktiv } | Select-Object -First 1
$planZiel   = $planVorher
if ($EnergieplanDanach -and $EnergieplanDanach -ne 'Vorheriger') {
    $planZiel = $plaene | Where-Object { $EnergieplanDanach -in $_.Guid, $_.Name } | Select-Object -First 1
    if (-not $planZiel) { throw "Energieplan '$EnergieplanDanach' nicht gefunden. Vorhanden: $(@($plaene | ForEach-Object { $_.Name }) -join ', ')" }
}
$konsole = Test-Konsole
if ($Aktion -in 'Herunterfahren', 'Energiesparen' -and -not $konsole -and $CountdownSekunden -gt 0 -and -not $WhatIfPreference) {
    throw 'Ohne bedienbare Konsole lässt sich der Countdown nicht abbrechen. Wenn das so gewollt ist: -CountdownSekunden 0.'
}

Write-Host "Prüfe $($Launcher -join ', ') ..."
$beobachtet = @{}
if ($NeuSuchen -and @($Launcher | Where-Object { $_ -in 'EA', 'Ubisoft' }).Count) { [void]@(Get-SpieleBibliotheken 'EA') }
$auftraege = @(Get-Auftraege)
# Steam und die Windows-Warteschlange melden einen Download sofort. Bei den übrigen Clients
# zeigt erst eine zweite Messung, ob sie schreiben oder Dateien wachsen.
$messbar = @($script:ProzessLaeuft.Values) -contains $true -or $script:NichtLesbar.ContainsKey('Aktivitaet')
if ($messbar -and -not @($auftraege | Where-Object { $_.Status -eq 'Aktiv' }).Count) {
    Wait-Startmessung
    $auftraege = @(Get-Auftraege)
}
$aktiv = @($auftraege | Where-Object Status -eq 'Aktiv')

foreach ($k in $script:NichtLesbar.Keys) {
    Write-Warning "$k kann nicht geprüft werden: $($script:NichtLesbar[$k])"
}
# Bei einem frühen Treffer läuft die Prüfung der übrigen Clients nach der Auswahl weiter
if (-not $messbar -or $script:MessDauer -ge $IntervallSekunden - 0.5) { Complete-Startpruefung $auftraege }
if ($aktiv.Count -eq 0) {
    Write-Host 'Keine aktiven Downloads gefunden.' -ForegroundColor Green
    # Messwerte zeigen, damit ein übersehener Download auffällt
    foreach ($c in $Launcher | Where-Object { $script:Rate.ContainsKey($_) }) {
        $laufend = @(Get-Process -Name $ClientProzesse[$c] -ErrorAction SilentlyContinue | ForEach-Object { $_.Name } | Sort-Object -Unique)
        if ($laufend.Count) {
            Write-Host ('  {0}: {1:N0} KB/s geschrieben, Schwelle {2} KB/s ({3})' -f $c, ($script:Rate[$c] / 1KB), ((Get-Schwelle $c) / 1KB), ($laufend -join ', ')) -ForegroundColor DarkGray
        }
    }
    return
}

Write-Host 'Aktive Downloads:' -ForegroundColor Cyan
$aktiv | ForEach-Object { Write-Host "  $(Format-Auftrag $_)" }

$kannSchlafen = Test-Energiesparen
if ($Aktion -eq 'Energiesparen' -and -not $kannSchlafen) {
    throw 'Dieser PC unterstützt keinen Energiesparmodus (Details: powercfg /A).'
}
if ($Aktion -eq 'Menue') {
    Write-Host "`nWas soll nach erfolgreichem Download passieren?"
    Write-Host '  [1] Herunterfahren'
    if ($kannSchlafen) { Write-Host '  [2] Energiesparmodus' }
    else { Write-Host '  [2] Energiesparmodus (auf diesem PC nicht verfügbar)' -ForegroundColor DarkGray }
    Write-Host '  [3] Nichts, der PC bleibt an'
    Write-Host '  [0] Abbrechen'
    do {
        $wahl = (Read-Host 'Auswahl').Trim()
        $gueltig = $wahl -in '0', '1', '3' -or ($wahl -eq '2' -and $kannSchlafen)
    } until ($gueltig)
    if ($wahl -eq '0') { return }
    $Aktion = @{ '1' = 'Herunterfahren'; '2' = 'Energiesparen'; '3' = 'Nichts' }[$wahl]
    if ($Aktion -ne 'Nichts' -and -not $konsole -and $CountdownSekunden -gt 0 -and -not $WhatIfPreference) {
        throw 'Diese Konsole nimmt keine einzelnen Tasten an, der Countdown wäre nicht abbrechbar. Bitte in einem normalen PowerShell-Fenster starten.'
    }
    if (-not $EnergieplanDanach) { $planZiel = Read-Energieplan $plaene }
}
Show-Unsicher $aktiv

# --- Warten ----------------------------------------------------------------

foreach ($a in $aktiv) { $beobachtet[$a.Schluessel] = $a }
$fertig     = @{}
$ruheSeit      = $null
$erfolg        = $false
$regulaer      = $false     # Bis zum Ende gewartet, nicht mit Strg+C oder Fehler beendet
$planGewechselt = $false
$zuletztAktiv  = Get-Date

try {
    $planSparen = $plaene | Where-Object { $_.Guid -eq $PlanDownload } | Select-Object -First 1
    if ($planVorher -and $planSparen -and -not $planSparen.Aktiv) {
        # Vorherigen Plan merken, falls das Fenster hart geschlossen wird
        if (-not $WhatIfPreference) {
            try {
                [void][IO.Directory]::CreateDirectory($DatenOrdner)
                [IO.File]::WriteAllText($PlanMerker, "$($planVorher.Guid) $PID")
            } catch { Write-Warning "Der bisherige Energieplan konnte nicht gespeichert werden: $_" }
        }
        $planGewechselt = $true
        $planGewechselt = Set-Energieplan $planSparen
    }
    # Automatischen Standby während des Downloads verhindern (Bildschirm darf ausgehen)
    if (-not $WhatIfPreference -and [DownloadWaechter.Power]::SetThreadExecutionState([uint32]2147483649) -eq 0) {
        Write-Warning 'Der automatische Standby konnte nicht gesperrt werden.'
    }
    Write-Host "`nWarte auf die Downloads. Strg+C beendet das Skript.`n"

    while ($true) {
        $runde = Update-Beobachtung
        if ($runde.Laeuft -or $runde.Offen.Count -eq 0) { $zuletztAktiv = Get-Date }

        if ($runde.Offen.Count -gt 0) {
            $ruheSeit = $null
            Write-Host ('{0:HH:mm:ss}  {1}' -f (Get-Date), ($runde.Offen -join "`n          "))
            if ($MaxWarteStunden -gt 0 -and ((Get-Date) - $zuletztAktiv).TotalHours -ge $MaxWarteStunden) {
                Write-Host "Seit $MaxWarteStunden Stunden kein aktiver Download mehr. Beende das Warten, der PC bleibt an." -ForegroundColor Yellow
                break
            }
        } elseif (-not $script:StartGeprueft) {
            # Die übrigen Clients sind noch nicht lange genug gemessen
        } elseif ($fertig.Count -eq 0) {
            Write-Host 'Es wurde kein Download erfolgreich abgeschlossen.' -ForegroundColor Yellow
            break
        } else {
            if ($null -eq $ruheSeit) {
                $ruheSeit = Get-Date
                Write-Host "Alles fertig. Prüfe $RuheSekunden Sekunden lang, ob weitere Downloads starten."
            }
            if (((Get-Date) - $ruheSeit).TotalSeconds -ge $RuheSekunden) {
                if ($Aktion -eq 'Nichts') { $erfolg = $true; break }
                $antwort = Wait-Countdown $(if ($Aktion -eq 'Herunterfahren') { 'Herunterfahren' } else { 'Energiesparmodus' })
                if ($antwort -eq 'Ok') { $erfolg = $fertig.Count -gt 0; break }
                if ($antwort -eq 'Abbruch') {
                    Write-Host 'Abgebrochen, der PC bleibt an.' -ForegroundColor Yellow
                    break
                }
                Write-Host 'Es ist wieder ein Download offen, warte weiter.' -ForegroundColor Yellow
                $ruheSeit = $null
            }
        }
        Start-Sleep -Seconds $IntervallSekunden
    }
    $regulaer = $true
}
finally {
    # Läuft auch bei Strg+C oder einem Fehler
    if (-not $WhatIfPreference) { [void][DownloadWaechter.Power]::SetThreadExecutionState([uint32]2147483648) }
    $ziel = if ($regulaer) { $planZiel } else { $planVorher }
    $jetztAktiv = Get-Energieplaene | Where-Object { $_.Aktiv } | Select-Object -First 1
    $erledigt = $true
    if ($ziel -and $jetztAktiv.Guid -ne $ziel.Guid) {
        # Einen inzwischen von Hand gewählten Plan nicht überschreiben
        if ($ziel.Guid -ne $planVorher.Guid -or ($planGewechselt -and $jetztAktiv.Guid -eq $PlanDownload)) { $erledigt = Set-Energieplan $ziel }
    }
    if ($planGewechselt -and $erledigt) { Remove-Item -LiteralPath $PlanMerker -ErrorAction SilentlyContinue }
}

# --- Aktion ----------------------------------------------------------------

if (-not $erfolg) { return }

switch ($Aktion) {
    'Herunterfahren' {
        if ($PSCmdlet.ShouldProcess('Dieser PC', 'Herunterfahren')) {
            # Kein /t über 0: Das würde /f einschließen und Programme zwangsweise beenden
            if ($Erzwingen) { & "$System32\shutdown.exe" /s /f /t 0 } else { & "$System32\shutdown.exe" /s /t 0 }
            # 1271 = ERROR_MACHINE_LOCKED: Gesperrt fährt Windows nur mit /f herunter
            if (-not $Erzwingen -and $LASTEXITCODE -eq 1271) {
                Write-Host 'Der PC ist gesperrt. Das Herunterfahren wird erzwungen.' -ForegroundColor Yellow
                & "$System32\shutdown.exe" /s /f /t 0
            }
            if ($LASTEXITCODE -ne 0) { Write-Warning "Windows hat das Herunterfahren abgelehnt (Code $LASTEXITCODE)." }
        }
    }
    'Energiesparen' {
        if ($PSCmdlet.ShouldProcess('Dieser PC', 'Energiesparmodus')) {
            Add-Type -AssemblyName System.Windows.Forms
            if (-not [System.Windows.Forms.Application]::SetSuspendState('Suspend', $false, $false)) {
                Write-Warning 'Windows hat den Energiesparmodus abgelehnt.'
            }
        }
    }
    'Nichts' { Write-Host 'Alle Downloads sind fertig.' -ForegroundColor Green }
}
