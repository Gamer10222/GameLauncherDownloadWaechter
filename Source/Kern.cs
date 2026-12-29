using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DownloadWaechter
{
    public enum Phase { Vorschau, Warten, Countdown }
    public enum Aktion { Herunterfahren, Energiesparen, Nichts }
    public enum Status { Aktiv, Fertig, Pausiert, Geplant, Fehler, Abgebrochen, Sonstiges, NichtLesbar, KeinInternet, ClientAus }

    public class Optionen
    {
        public Aktion Aktion = Aktion.Herunterfahren;
        public string PlanDanach = "";          // GUID oder leer = vorheriger Plan
        public int LeerlaufSekunden = 600;
        public int SchwelleKBs = 200;
        public int SchwelleGogKBs = 1000;       // GOG schreibt auch ohne Download
        public double Schwelle(string client) { return 1024.0 * (client == "GOG" ? SchwelleGogKBs : SchwelleKBs); }
        public int RuheSekunden = 90;
        public int CountdownSekunden = 60;
        public string Sprache = "";             // de, en oder leer = Windows-Anzeigesprache
        public bool Erzwingen;
        public bool Test;
        public string Ordner = "";              // Zusätzliche Ordner, mit ; getrennt
        public List<string> Clients = new List<string>(Kern.AlleClients);
        public Optionen Kopie() { var o = (Optionen)MemberwiseClone(); o.Clients = new List<string>(Clients); return o; }
    }

    public class Auftrag
    {
        public string Client, Id, Name, Pfad, Hinweis;
        public Status Status;
        public long Gesamt, Geladen, ZuSchreiben, Geschrieben;
        public bool Geschaetzt;                 // Geladen ist zwischen zwei echten Ständen geschätzt
        public string Schluessel { get { return Client + "|" + Id; } }
        public Auftrag Mit(Status s) { var a = (Auftrag)MemberwiseClone(); a.Status = s; return a; }
    }

    public class ClientStand
    {
        public string Name, Fehler;
        public bool Gewaehlt, Laeuft, Aktiv;
        public double Rate;
    }

    public class Schnappschuss
    {
        public Phase Phase;
        public List<ClientStand> Clients = new List<ClientStand>();
        public List<Auftrag> Auftraege = new List<Auftrag>();
        public HashSet<string> Beobachtet = new HashSet<string>();
        public bool VollGemessen, Test;
        public double CountdownRest, RuheRest;
    }

    public class Kern
    {
        public static readonly string[] AlleClients = { "Steam", "Epic", "GOG", "Ubisoft", "EA", "Xbox" };
        const double Fenster = 15;               // Messfenster in Sekunden
        const double MaxWarteStunden = 6;

        // Prozesse, deren Schreibaktivität auf einen Download hinweist
        static readonly Dictionary<string, string[]> ClientProzesse = new Dictionary<string, string[]> {
            { "Epic", new[] { "EpicGamesLauncher" } },
            { "GOG", new[] { "GalaxyClient", "GalaxyClientService", "GalaxyCommunication" } },
            { "Ubisoft", new[] { "upc", "UbisoftConnect", "Uplay" } },
            { "EA", new[] { "EADesktop", "EABackgroundService" } },
            { "Xbox", new[] { "GamingServices", "GamingServicesNet", "XboxPcApp", "XboxPcAppFT" } }
        };
        // Läuft keiner dieser Prozesse mehr, ist Ruhe kein Zeichen für einen fertigen Download
        static readonly Dictionary<string, string[]> HauptProzesse = new Dictionary<string, string[]> {
            { "Epic", new[] { "EpicGamesLauncher" } }, { "GOG", new[] { "GalaxyClient" } },
            { "Ubisoft", new[] { "upc", "UbisoftConnect", "Uplay" } }, { "EA", new[] { "EADesktop" } },
            { "Xbox", new[] { "GamingServices", "GamingServicesNet", "XboxPcApp", "XboxPcAppFT" } }
        };

        public event Action<Schnappschuss> Neu;
        public event Action<Func<string>> Meldung;       // Text in der gerade gewählten Sprache
        public event Action<Func<string>, bool> Beendet;      // Text, Erfolg

        readonly Stopwatch uhr = Stopwatch.StartNew();
        double Jetzt { get { return uhr.Elapsed.TotalSeconds; } }
        readonly AutoResetEvent wecker = new AutoResetEvent(false);
        readonly object schloss = new object();
        Thread faden;
        volatile bool ende, stopp, neuSuchen;
        Optionen anstehend;                             // Startbefehl der Oberfläche
        Optionen wunsch;                                // Aktuelle Einstellungen in der Vorschau
        Optionen opt;

        Phase phase = Phase.Vorschau;

        // Messung
        class Probe { public double Zeit; public Dictionary<string, double> Bytes; }
        readonly List<Probe> proben = new List<Probe>();
        Dictionary<string, double> zaehler = new Dictionary<string, double>();      // Prozess -> Bytes
        readonly Dictionary<string, double> summe = new Dictionary<string, double>(); // Client -> Bytes gesamt
        readonly Dictionary<string, double> aktivitaet = new Dictionary<string, double>();
        readonly Dictionary<string, double> rate = new Dictionary<string, double>();
        readonly Dictionary<string, bool> hauptLaeuft = new Dictionary<string, bool>();
        readonly Dictionary<string, bool> laeuft = new Dictionary<string, bool>();
        double letzteMessung = -1;
        bool vollGemessen, offline;
        readonly SteamFortschritt fortschritt = new SteamFortschritt();
        string steamProzess;                            // PID und Startzeit
        double steamBytes;

        // Dateien
        class Roh { public string Id, Name, Stand, Pfad; }
        class Merkmal { public string Stand; public double Geaendert; }
        readonly Dictionary<string, List<Roh>> roh = new Dictionary<string, List<Roh>>();
        readonly Dictionary<string, List<Auftrag>> direkt = new Dictionary<string, List<Auftrag>>();
        readonly Dictionary<string, Merkmal> merkmale = new Dictionary<string, Merkmal>();
        readonly HashSet<string> ignoriert = new HashSet<string>();
        readonly HashSet<string> geprueft = new HashSet<string>();
        readonly Dictionary<string, string> fehler = new Dictionary<string, string>();
        readonly Dictionary<string, string> xboxVersion = new Dictionary<string, string>();
        readonly HashSet<string> gemeldet = new HashSet<string>();
        Dictionary<string, List<string>> bibliotheken;
        string bibliothekenOrdner;
        double naechsteDirekt, naechsteDateien;

        // Überwachung
        readonly Dictionary<string, Auftrag> beobachtet = new Dictionary<string, Auftrag>();
        readonly HashSet<string> fertig = new HashSet<string>();
        double ruheSeit = -1, zuletztAktiv, countdownEnde;
        Guid? planVorher;
        bool planGewechselt;

        static string Umgebung(string name) { return Environment.GetEnvironmentVariable(name) ?? ""; }
        public static string DatenOrdner { get { return Path.Combine(Umgebung("LOCALAPPDATA"), "GameLauncher-DownloadWaechter"); } }
        static string PlanMerker { get { return Path.Combine(DatenOrdner, "Energieplan-App.txt"); } }

        // --- Schnittstelle zur Oberfläche ------------------------------------

        public Kern(Optionen start) { wunsch = start.Kopie(); opt = wunsch; }

        public void Los()
        {
            faden = new Thread(Schleife) { IsBackground = true, Name = "Waechter" };
            faden.Start();
        }
        public void Einstellen(Optionen o) { lock (schloss) wunsch = o.Kopie(); }
        public void Starten(Optionen o) { lock (schloss) { stopp = false; anstehend = o.Kopie(); } wecker.Set(); }
        public void Stoppen() { stopp = true; lock (schloss) anstehend = null; wecker.Set(); }
        public void Auffrischen() { wecker.Set(); }
        public void NeuSuchen() { neuSuchen = true; wecker.Set(); }
        public void Schliessen() { ende = true; stopp = true; wecker.Set(); if (faden != null) faden.Join(8000); }

        void Melde(Func<string> text) { var m = Meldung; if (m != null) m(text); }

        // --- Hauptschleife ---------------------------------------------------

        void Schleife()
        {
            try { PlanNachAbsturz(); } catch (Exception e) { Melde(() => Txt.S("Energieplan: ", "Power plan: ") + e.Message); }
            double tickEnde = Jetzt;
            while (!ende)
            {
                try
                {
                    double luecke = Jetzt - tickEnde;
                    if (luecke > 60) NachPause(luecke);
                    Tick();
                }
                catch (Exception e) { Melde(() => Txt.S("Prüfung fehlgeschlagen: ", "Check failed: ") + e.Message); }
                tickEnde = Jetzt;
                if (ende) break;
                wecker.WaitOne(phase == Phase.Countdown ? 1000 : phase == Phase.Warten ? 5000 : 2000);
            }
            if (phase != Phase.Vorschau) Aufraeumen(false);
        }

        // War der PC zwischendurch im Standby, zählt diese Zeit nicht als Ruhe
        void NachPause(double luecke)
        {
            foreach (string c in aktivitaet.Keys.ToList()) aktivitaet[c] += luecke;
            proben.Clear();
            letzteMessung = -1;
            zuletztAktiv += luecke;
            ruheSeit = -1;
            if (phase == Phase.Countdown) phase = Phase.Warten;
            if (phase != Phase.Vorschau) Melde(() => Txt.S("Der PC war im Standby, prüfe weiter.", "The PC was in standby, checking again."));
        }

        void Tick()
        {
            Optionen start;
            lock (schloss) { start = anstehend; anstehend = null; if (phase == Phase.Vorschau && start == null) opt = wunsch; }
            if (stopp && phase != Phase.Vorschau) { Abschluss(() => Txt.S("Überwachung beendet, der PC bleibt an.", "Monitoring stopped, the PC stays on."), false, phase == Phase.Countdown); }
            stopp = false;
            if (neuSuchen) { neuSuchen = false; bibliotheken = null; Bibliotheken(true); naechsteDateien = 0; }

            if (start != null && phase == Phase.Vorschau) { opt = start; Beginne(); }
            else if (phase == Phase.Vorschau)
            {
                var alle = Auftraege();
                if (vollGemessen) foreach (var a in alle) if (a.Status == Status.Pausiert) ignoriert.Add(a.Schluessel);
                Zeige(alle);
            }
            else Ueberwache();
        }

        void Beginne()
        {
            var alle = Auftraege();
            var aktive = alle.Where(a => a.Status == Status.Aktiv).ToList();
            if (aktive.Count == 0) { Zeige(alle); Ende(() => Txt.S("Es läuft kein Download mehr.", "No download is running any more."), false); return; }
            beobachtet.Clear(); fertig.Clear();
            foreach (var a in aktive) beobachtet[a.Schluessel] = a;
            ruheSeit = -1; zuletztAktiv = Jetzt;
            phase = Phase.Warten;
            Melde(() => Txt.S("Überwachung gestartet: ", "Monitoring started: ") + string.Join(", ", aktive.Select(a => a.Client).Distinct()));
            PlanSparen();
            if (!opt.Test && Win.SetThreadExecutionState(0x80000001) == 0) Melde(() => Txt.S("Der automatische Standby konnte nicht gesperrt werden.", "Automatic standby could not be blocked."));
            Zeige(alle);
        }

        void Ueberwache()
        {
            if (phase == Phase.Countdown && Jetzt >= countdownEnde) naechsteDirekt = naechsteDateien = 0;   // Letzte Prüfung vollständig
            bool ablauf = phase == Phase.Countdown && Jetzt >= countdownEnde;
            bool aktiv; int offen;
            var alle = Auftraege();
            Beobachte(alle, out offen, out aktiv);
            if (aktiv || offen == 0) zuletztAktiv = Jetzt;

            if (offen > 0)
            {
                ruheSeit = -1;
                if (phase == Phase.Countdown) { phase = Phase.Warten; Melde(() => Txt.S("Es ist wieder ein Download offen, warte weiter.", "Another download is open, still waiting.")); }
                if (Jetzt - zuletztAktiv > MaxWarteStunden * 3600) { Abschluss(() => Txt.S("Seit 6 Stunden kein aktiver Download mehr. Der PC bleibt an.", "No active download for 6 hours. The PC stays on."), false, true); return; }
            }
            else if (!vollGemessen) { }                 // Die übrigen Clients sind noch nicht lange genug gemessen
            else if (fertig.Count == 0) { Abschluss(() => Txt.S("Es wurde kein Download erfolgreich abgeschlossen. Der PC bleibt an.", "No download finished successfully. The PC stays on."), false, true); return; }
            else if (phase == Phase.Warten)
            {
                if (ruheSeit < 0) { ruheSeit = Jetzt; int ruhe = opt.RuheSekunden; Melde(() => Txt.S("Alles fertig. Prüfe ", "All done. Watching ") + ruhe + Txt.S(" Sekunden lang, ob weitere Downloads starten.", " seconds for new downloads.")); }
                if (Jetzt - ruheSeit >= opt.RuheSekunden)
                {
                    if (opt.Aktion == Aktion.Nichts) { Abschluss(() => Txt.S("Alle Downloads sind fertig.", "All downloads are finished."), true, true); return; }
                    phase = Phase.Countdown;
                    countdownEnde = Jetzt + opt.CountdownSekunden;
                }
            }
            else if (ablauf)
            {
                if (stopp) return;                      // Abbruch in letzter Sekunde, erledigt der nächste Tick
                Aktion a = opt.Aktion;
                bool test = opt.Test;
                Abschluss(() => test ? Txt.S("Downloads fertig. Testlauf, der PC bleibt an.", "Downloads finished. Test run, the PC stays on.") : a == Aktion.Herunterfahren ? Txt.S("Downloads fertig, der PC fährt herunter.", "Downloads finished, the PC is shutting down.") : Txt.S("Downloads fertig, der PC geht in den Energiesparmodus.", "Downloads finished, the PC is going to sleep."), true, true);
                Ausfuehren(a);
                return;
            }
            Zeige(alle);
        }

        void Beobachte(List<Auftrag> alle, out int offen, out bool aktiv)
        {
            var jetzt = new Dictionary<string, Auftrag>();
            foreach (var a in alle)
            {
                jetzt[a.Schluessel] = a;
                if (a.Status != Status.Aktiv) continue;
                beobachtet[a.Schluessel] = a;
                fertig.Remove(a.Schluessel);
            }
            offen = 0; aktiv = false;
            foreach (string key in beobachtet.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
            {
                Auftrag a;
                if (!jetzt.TryGetValue(key, out a))
                {
                    // Als fertig gemeldet und nur aus der Liste verschwunden, oder schon entfernt
                    if (fertig.Contains(key) || !beobachtet.ContainsKey(key)) continue;
                    a = beobachtet[key].Mit(StatusVerschwunden(beobachtet[key]));
                    if (a.Status == Status.NichtLesbar) alle.Add(a);
                }
                Status s = a.Status;
                if (a.Client != "Steam" && fehler.ContainsKey("Aktivitaet")) s = Status.NichtLesbar;
                if (s == Status.Fertig)
                {
                    if (fertig.Add(key)) Melde(() => Txt.S("Fertig: ", "Finished: ") + a.Client + (a.Id == "*" ? "" : ": " + a.Name));
                }
                else if (s == Status.Abgebrochen)
                {
                    Melde(() => Txt.S("Abgebrochen oder entfernt: ", "Cancelled or removed: ") + a.Client + ": " + (a.Id == "*" ? Txt.S("Client beendet, Ergebnis unklar", "client closed, result unknown") : a.Name));
                    beobachtet.Remove(key); fertig.Remove(key);
                    // Die Schreibaktivität gehörte zu diesem Download und zählt nicht als Erfolg
                    if (!beobachtet.Values.Any(b => b.Client == a.Client && b.Id != "*"))
                    {
                        aktivitaet.Remove(a.Client); proben.Clear();
                        beobachtet.Remove(a.Client + "|*"); fertig.Remove(a.Client + "|*");
                    }
                }
                else { fertig.Remove(key); offen++; if (s == Status.Aktiv) aktiv = true; }
            }
            // Für Steam gibt es keine zweite Prüfung über die Schreibaktivität
            if (fehler.ContainsKey("Steam")) offen++;
        }

        Status StatusVerschwunden(Auftrag a)
        {
            if (fehler.ContainsKey(a.Client)) return Status.NichtLesbar;
            if (a.Pfad != null)
            {
                string eltern = Path.GetDirectoryName(a.Pfad);
                if (File.Exists(a.Pfad) || Directory.Exists(a.Pfad) || (eltern != null && !Directory.Exists(eltern))) return Status.NichtLesbar;
            }
            if (a.Client == "Xbox" && a.Id != "*")
            {
                // Fertige Einträge verschwinden aus der Warteschlange. Bei Updates zählt nur eine neue Version.
                try
                {
                    string v = Xbox.Version(a.Id), alt;
                    xboxVersion.TryGetValue(a.Id, out alt);
                    if (v != "" && v != (alt ?? "")) return Status.Fertig;
                }
                catch (Exception) { return Status.NichtLesbar; }
            }
            return Status.Abgebrochen;
        }

        void Abschluss(Func<string> text, bool erfolg, bool regulaer) { Aufraeumen(regulaer); Ende(text, erfolg); Zeige(new List<Auftrag>()); naechsteDirekt = naechsteDateien = 0; }
        void Ende(Func<string> text, bool erfolg) { Melde(text); var b = Beendet; if (b != null) b(text, erfolg); }

        void Aufraeumen(bool regulaer)
        {
            phase = Phase.Vorschau;
            ruheSeit = -1;
            if (!opt.Test) Win.SetThreadExecutionState(0x80000000);
            try { PlanZurueck(regulaer); } catch (Exception e) { Melde(() => Txt.S("Energieplan: ", "Power plan: ") + e.Message); }
        }

        void Ausfuehren(Aktion a)
        {
            if (opt.Test) { Melde(() => Txt.S("Testlauf: ", "Test run: ") + (a == Aktion.Herunterfahren ? Txt.S("Herunterfahren", "shutdown") : Txt.S("Energiesparmodus", "sleep")) + Txt.S(" wurde nicht ausgeführt.", " was not carried out.")); return; }
            if (a == Aktion.Energiesparen)
            {
                if (!Win.SetSuspendState(false, false, false)) Ende(() => Txt.S("Windows hat den Energiesparmodus abgelehnt.", "Windows refused to go to sleep."), false);
                return;
            }
            // Kein /t über 0: Das würde /f einschließen und Programme zwangsweise beenden
            int code = Shutdown(opt.Erzwingen);
            // 1271 = ERROR_MACHINE_LOCKED: Gesperrt fährt Windows nur mit /f herunter
            if (code == 1271 && !opt.Erzwingen) { Melde(() => Txt.S("Der PC ist gesperrt. Das Herunterfahren wird erzwungen.", "The PC is locked. Forcing the shutdown.")); code = Shutdown(true); }
            if (code != 0) Ende(() => Txt.S("Windows hat das Herunterfahren abgelehnt (Code ", "Windows refused to shut down (code ") + code + ").", false);
        }

        static int Shutdown(bool erzwingen)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), erzwingen ? "/s /f /t 0" : "/s /t 0") { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(info)) { p.WaitForExit(); return p.ExitCode; }
        }

        void Zeige(List<Auftrag> alle)
        {
            var n = Neu;
            if (n == null) return;
            var s = new Schnappschuss { Phase = phase, VollGemessen = vollGemessen, Test = opt.Test };
            foreach (string c in AlleClients)
            {
                var k = new ClientStand { Name = c, Gewaehlt = opt.Clients.Contains(c) };
                bool l; double r; string f;
                laeuft.TryGetValue(c, out l); rate.TryGetValue(c, out r);
                if (fehler.TryGetValue(c, out f) || (c != "Steam" && fehler.TryGetValue("Aktivitaet", out f))) k.Fehler = f;
                k.Laeuft = l; k.Rate = r;
                k.Aktiv = alle.Any(a => a.Client == c && a.Status == Status.Aktiv);
                s.Clients.Add(k);
            }
            // Die reine Schreibaktivität nur zeigen, wenn der Client keinen Download beim Namen nennt
            foreach (var a in alle)
            {
                if (a.Id == "*" && alle.Any(b => b.Client == a.Client && b.Id != "*" && b.Status == Status.Aktiv)) continue;
                bool gesehen = phase != Phase.Vorschau && beobachtet.ContainsKey(a.Schluessel);
                if (a.Status == Status.Sonstiges || a.Status == Status.Abgebrochen || (a.Status == Status.Fertig && !gesehen)) continue;
                s.Auftraege.Add(a);
                if (gesehen) s.Beobachtet.Add(a.Schluessel);
            }
            if (phase == Phase.Countdown) s.CountdownRest = Math.Max(0, countdownEnde - Jetzt);
            if (phase == Phase.Warten && ruheSeit >= 0) s.RuheRest = Math.Max(0, opt.RuheSekunden - (Jetzt - ruheSeit));
            n(s);
        }

        // --- Energiepläne ----------------------------------------------------

        void PlanSparen()
        {
            planVorher = null; planGewechselt = false;
            if (opt.Test) return;
            planVorher = Plaene.Aktiv();
            if (planVorher == null || planVorher == Plaene.Sparen) return;
            if (!Plaene.Alle().Any(p => p.Guid == Plaene.Sparen)) { Melde(() => Txt.S("Der Energiesparplan ist auf diesem PC nicht vorhanden, der aktuelle Plan bleibt.", "This PC has no power saver plan, keeping the current plan.")); return; }
            try { Directory.CreateDirectory(DatenOrdner); File.WriteAllText(PlanMerker, planVorher.Value.ToString()); }
            catch (Exception e) { Melde(() => Txt.S("Der bisherige Energieplan konnte nicht gespeichert werden: ", "The previous power plan could not be saved: ") + e.Message); }
            planGewechselt = Plaene.Setze(Plaene.Sparen);
            bool um = planGewechselt; string plan = Plaene.Name(Plaene.Sparen);
            Melde(() => um ? Txt.S("Energieplan aktiv: ", "Active power plan: ") + plan : Txt.S("Der Energieplan konnte nicht umgeschaltet werden.", "The power plan could not be changed."));
            if (!planGewechselt) File.Delete(PlanMerker);
        }

        void PlanZurueck(bool regulaer)
        {
            if (opt.Test || planVorher == null) return;
            Guid g, ziel = planVorher.Value;
            if (regulaer && Guid.TryParse(opt.PlanDanach, out g)) ziel = g;
            Guid? aktiv = Plaene.Aktiv();
            bool erledigt = true;
            // Einen inzwischen von Hand gewählten Plan nicht überschreiben
            if (aktiv != ziel && (ziel != planVorher.Value || (planGewechselt && aktiv == Plaene.Sparen)))
            {
                erledigt = Plaene.Setze(ziel);
                string plan = Plaene.Name(ziel);
                Melde(() => erledigt ? Txt.S("Energieplan aktiv: ", "Active power plan: ") + plan : Txt.S("Der Energieplan konnte nicht zurückgestellt werden.", "The power plan could not be restored."));
            }
            if (planGewechselt && erledigt) File.Delete(PlanMerker);
            planVorher = null; planGewechselt = false;
        }

        void PlanNachAbsturz()
        {
            if (!File.Exists(PlanMerker)) return;
            Guid alt;
            if (Guid.TryParse(File.ReadAllText(PlanMerker).Trim(), out alt) && Plaene.Aktiv() == Plaene.Sparen && Plaene.Alle().Any(p => p.Guid == alt))
            {
                if (!Plaene.Setze(alt)) return;
                string plan = Plaene.Name(alt);
                Melde(() => Txt.S("Der letzte Lauf wurde nicht sauber beendet, Energieplan wiederhergestellt: ", "The last run did not end cleanly, power plan restored: ") + plan);
            }
            File.Delete(PlanMerker);
        }

        // --- Aufträge sammeln ------------------------------------------------

        List<Auftrag> Auftraege()
        {
            try { Messen(); fehler.Remove("Aktivitaet"); }
            catch (Exception e) { fehler["Aktivitaet"] = e.Message; vollGemessen = true; }

            bool direktFaellig = Jetzt >= naechsteDirekt, dateienFaellig = Jetzt >= naechsteDateien;
            foreach (string c in AlleClients)
            {
                if (!opt.Clients.Contains(c)) { roh.Remove(c); direkt.Remove(c); fehler.Remove(c); continue; }
                bool neu = !direkt.ContainsKey(c);
                bool faellig = c == "Steam" || c == "Xbox" ? direktFaellig || neu : dateienFaellig || neu;
                if (!faellig) continue;
                try
                {
                    var d = new List<Auftrag>(); var r = new List<Roh>();
                    string warnung = null;
                    if (c == "Steam") SteamLesen(d);
                    else if (c == "Xbox") XboxLesen(d);
                    else if (c == "Epic") warnung = EpicLesen(d, r);
                    else if (c == "Ubisoft" || c == "EA")
                    {
                        // Ohne laufenden Client lädt nichts, dann die Spieleordner nicht durchsuchen
                        bool l; laeuft.TryGetValue(c, out l);
                        if (!l && !geprueft.Contains(c) && !fehler.ContainsKey("Aktivitaet")) { continue; }
                        OrdnerLesen(c, d, r);
                    }
                    direkt[c] = d; roh[c] = r;
                    if (warnung == null) fehler.Remove(c); else fehler[c] = warnung;
                }
                catch (Exception e) { fehler[c] = e.Message; direkt[c] = new List<Auftrag>(); roh[c] = new List<Roh>(); }
            }
            if (direktFaellig) naechsteDirekt = Jetzt + 4.5;
            if (dateienFaellig) naechsteDateien = Jetzt + Fenster - 0.5;

            var alle = new List<Auftrag>();
            foreach (string c in AlleClients)
            {
                if (!opt.Clients.Contains(c)) continue;
                List<Auftrag> d; List<Roh> r;
                if (direkt.TryGetValue(c, out d)) alle.AddRange(d);
                if (roh.TryGetValue(c, out r)) { Unfertige(c, r, alle); if (!fehler.ContainsKey(c)) geprueft.Add(c); }
                AktivitaetsAuftrag(c, alle);
            }
            return alle;
        }

        // Unterscheidet laufende Downloads von liegen gebliebenen Dateien
        void Unfertige(string client, List<Roh> liste, List<Auftrag> alle)
        {
            foreach (var u in liste)
            {
                string key = client + "|" + u.Id;
                Merkmal alt;
                merkmale.TryGetValue(key, out alt);
                double geaendert = alt != null ? alt.Geaendert : double.NegativeInfinity;
                // Gewachsen oder seit der ersten Prüfung dieses Clients neu hinzugekommen
                if ((alt != null && alt.Stand != u.Stand) || (alt == null && geprueft.Contains(client))) { geaendert = Jetzt; ignoriert.Remove(key); }
                merkmale[key] = new Merkmal { Stand = u.Stand, Geaendert = geaendert };
                bool aktiv = Jetzt - geaendert < opt.LeerlaufSekunden || (liste.Count == 1 && !ignoriert.Contains(key) && KuerzlichAktiv(client));
                alle.Add(new Auftrag { Client = client, Id = u.Id, Name = u.Name, Pfad = u.Pfad, Status = aktiv ? Status.Aktiv : Status.Pausiert });
            }
            // Fertige vergessen, damit ein erneuter Download als neu gilt
            var ids = new HashSet<string>(liste.Select(u => client + "|" + u.Id));
            foreach (string k in merkmale.Keys.Where(k => k.StartsWith(client + "|", StringComparison.Ordinal) && !ids.Contains(k)).ToList())
                if (!fehler.ContainsKey(client)) { merkmale.Remove(k); ignoriert.Remove(k); }
        }

        bool KuerzlichAktiv(string c) { double t; return aktivitaet.TryGetValue(c, out t) && Jetzt - t < opt.LeerlaufSekunden; }

        void AktivitaetsAuftrag(string c, List<Auftrag> alle)
        {
            double t, r; bool h;
            if (!aktivitaet.TryGetValue(c, out t)) return;
            rate.TryGetValue(c, out r); hauptLaeuft.TryGetValue(c, out h);
            var a = new Auftrag { Client = c, Id = "*", Name = c == "Xbox" ? Txt.S("Download der Xbox-App", "Xbox app download") : "Download in " + c };
            if (KuerzlichAktiv(c))
            {
                bool schreibt = r >= opt.Schwelle(c);
                a.Status = offline && !schreibt ? Status.KeinInternet : Status.Aktiv;
                if (!schreibt && !offline)
                {
                    var rest = TimeSpan.FromSeconds(Math.Max(0, opt.LeerlaufSekunden - (Jetzt - t)));
                    a.Hinweis = Txt.S("Gerade ruhig, gilt in ", "Quiet right now, counts as finished in ") + (int)rest.TotalMinutes + ":" + rest.Seconds.ToString("00") + Txt.S(" min als fertig", " min");
                }
            }
            else if (h) a.Status = Status.Fertig;
            else return;                                // Client beendet: gilt nicht als Erfolg
            alle.Add(a);
        }

        // --- Schreibaktivität ------------------------------------------------

        void Messen()
        {
            var neu = new Dictionary<string, double>();
            var prozesse = new List<KeyValuePair<string, KeyValuePair<uint, KeyValuePair<string, double>>>>();
            bool xboxApp = false;
            using (var suche = new ManagementObjectSearcher("SELECT Name, ProcessId, CreationDate, WriteTransferCount FROM Win32_Process"))
            using (var liste = suche.Get())
                foreach (ManagementObject p in liste)
                    using (p)
                    {
                        string n = Regex.Replace("" + p["Name"], @"\.exe$", "", RegexOptions.IgnoreCase);
                        uint pid = Convert.ToUInt32(p["ProcessId"]);
                        prozesse.Add(new KeyValuePair<string, KeyValuePair<uint, KeyValuePair<string, double>>>(n,
                            new KeyValuePair<uint, KeyValuePair<string, double>>(pid, new KeyValuePair<string, double>(pid + "|" + p["CreationDate"], Convert.ToDouble(p["WriteTransferCount"] ?? 0)))));
                        if (n.StartsWith("XboxPcApp", StringComparison.OrdinalIgnoreCase)) xboxApp = true;
                    }
            // Bei offener Xbox-App kann auch die Windows-Übermittlungsoptimierung das Spiel laden
            uint doPid = 0;
            if (xboxApp && opt.Clients.Contains("Xbox"))
                using (var suche = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Service WHERE Name='DoSvc'"))
                using (var liste = suche.Get())
                    foreach (ManagementObject d in liste) using (d) doPid = Convert.ToUInt32(d["ProcessId"] ?? 0);

            double jetzt = Jetzt;
            var steam = prozesse.Where(p => p.Key.Equals("steam", StringComparison.OrdinalIgnoreCase)).Select(p => p.Value.Value).ToList();
            laeuft["Steam"] = steam.Count > 0;
            steamProzess = steam.Count > 0 ? steam[0].Key : null;
            steamBytes = steam.Count > 0 ? steam[0].Value : 0;
            foreach (string c in ClientProzesse.Keys)
            {
                double s; summe.TryGetValue(c, out s);
                bool l = false, h = false;
                foreach (var p in prozesse)
                {
                    bool eigen = ClientProzesse[c].Contains(p.Key, StringComparer.OrdinalIgnoreCase);
                    if (HauptProzesse[c].Contains(p.Key, StringComparer.OrdinalIgnoreCase)) h = true;
                    if (eigen) l = true;
                    else if (!(c == "Xbox" && doPid != 0 && p.Value.Key == doPid)) continue;
                    string id = p.Value.Value.Key; double bytes = p.Value.Value.Value, alt;
                    neu[id] = bytes;
                    if (zaehler.TryGetValue(id, out alt) && bytes > alt) s += bytes - alt;
                }
                summe[c] = s; laeuft[c] = l; hauptLaeuft[c] = h;
            }
            zaehler = neu;

            // Gleitendes Fenster: aktiv, wenn über 15 Sekunden im Schnitt die Mindestrate erreicht ist.
            // Eine kurze Schreibspitze reicht dafür nicht.
            proben.Add(new Probe { Zeit = jetzt, Bytes = new Dictionary<string, double>(summe) });
            while (proben.Count > 2 && proben[1].Zeit <= jetzt - Fenster) proben.RemoveAt(0);
            var erste = proben[0];
            var kurz = proben.LastOrDefault(p => p.Zeit <= jetzt - 3.5) ?? erste;
            double dauer = jetzt - erste.Zeit;
            if (dauer >= Fenster - 0.5) vollGemessen = true;
            foreach (string c in ClientProzesse.Keys)
            {
                rate[c] = jetzt - kurz.Zeit > 0.5 ? (summe[c] - kurz.Bytes[c]) / (jetzt - kurz.Zeit) : 0;
                if (!opt.Clients.Contains(c)) { aktivitaet.Remove(c); continue; }
                if (dauer > 0 && summe[c] - erste.Bytes[c] >= opt.Schwelle(c) * Math.Max(dauer, Fenster)) aktivitaet[c] = jetzt;
            }

            // Ohne Internet ist Ruhe kein Zeichen für einen fertigen Download: Wartezeit anhalten
            offline = aktivitaet.Count > 0 && !Internet();
            if (offline && letzteMessung >= 0)
                foreach (string c in aktivitaet.Keys.ToList())
                    if (aktivitaet[c] < jetzt && jetzt - aktivitaet[c] < opt.LeerlaufSekunden + (jetzt - letzteMessung)) aktivitaet[c] += jetzt - letzteMessung;
            letzteMessung = jetzt;
        }

        static bool Internet()
        {
            // Fragt nur den Status ab, den Windows schon kennt; sendet selbst nichts
            try { dynamic n = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))); return (bool)n.IsConnectedToInternet; }
            catch (Exception) { return true; }
        }

        // --- Pfade -----------------------------------------------------------

        // Pfade aus Dateien und Registry nur auf lokalen Laufwerken benutzen. Schon die Prüfung,
        // ob ein Netzwerkpfad existiert, kann eine Anmeldung am fremden Server auslösen.
        bool Lokal(string pfad)
        {
            if (string.IsNullOrEmpty(pfad)) return false;
            if (Regex.IsMatch(pfad, @"^[A-Za-z]:([\\/]|$)"))
            {
                var t = new DriveInfo(pfad.Substring(0, 1)).DriveType;
                if (t == DriveType.Fixed || t == DriveType.Removable) return true;
            }
            if (gemeldet.Add(pfad)) Melde(() => Txt.S("Übersprungen, kein lokaler Pfad: ", "Skipped, not a local path: ") + Sauber(pfad));
            return false;
        }

        static string Sauber(string s) { return Regex.Replace(s ?? "", @"\p{C}", ""); }
        static string Lies(string datei)
        {
            using (var s = new FileStream(datei, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
        }
        static object RegWert(RegistryKey wurzel, string schluessel, string wert)
        {
            using (var k = wurzel.OpenSubKey(schluessel)) return k == null ? null : k.GetValue(wert);
        }
        IEnumerable<string> EigeneOrdner() { return (opt.Ordner ?? "").Split(';').Select(o => o.Trim().Trim('"').TrimEnd('\\')).Where(o => o != ""); }

        // --- Steam -----------------------------------------------------------

        void SteamLesen(List<Auftrag> aus)
        {
            var pfade = new List<string>();
            foreach (string o in EigeneOrdner()) if (Directory.Exists(o + @"\steamapps")) pfade.Add(o);
            foreach (object k in new[] { RegWert(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"), RegWert(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath") })
            {
                string p = (k as string ?? "").Replace('/', '\\').TrimEnd('\\');
                if (p != "" && Lokal(p) && Directory.Exists(p + @"\steamapps")) pfade.Add(p);
            }
            foreach (string s in pfade.ToList())
            {
                string vdf = s + @"\steamapps\libraryfolders.vdf";
                if (!File.Exists(vdf)) continue;
                foreach (Match m in Regex.Matches(Lies(vdf), "\"path\"\\s+\"([^\"]+)\""))
                {
                    string p = m.Groups[1].Value.Replace(@"\\", @"\").TrimEnd('\\');
                    if (!pfade.Contains(p, StringComparer.OrdinalIgnoreCase) && Lokal(p)) pfade.Add(p);
                }
            }
            bool an; laeuft.TryGetValue("Steam", out an);
            foreach (string p in pfade.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(p + @"\steamapps")) continue;
                foreach (string f in Directory.GetFiles(p + @"\steamapps", "appmanifest_*.acf")) SteamManifest(f, an, aus);
            }

            // Zwischen zwei Ständen im Manifest den Fortschritt schätzen
            string log = pfade.Select(p => p + @"\logs\content_log.txt").FirstOrDefault(File.Exists);
            fortschritt.Takt(log, steamProzess, steamBytes, DateTime.Now);
            int aktive = aus.Count(a => a.Status == Status.Aktiv);
            foreach (var a in aus)
            {
                if (a.Status == Status.Fertig) fortschritt.Vergiss(a.Id);
                if (a.Status != Status.Aktiv) continue;
                long echt = a.Geladen;
                a.Geladen = fortschritt.Schaetze(a.Id, aktive == 1, a.Gesamt, echt, a.ZuSchreiben, a.Geschrieben);
                a.Geschaetzt = a.Geladen != echt;
            }
        }

        static void SteamManifest(string datei, bool an, List<Auftrag> aus)
        {
            string text;
            // Steam schreibt die Datei evtl. gerade: beim nächsten Durchlauf erneut lesen
            try { text = Lies(datei); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
            Func<string, string> feld = n => { var m = Regex.Match(text, "(?m)^\\s*\"" + n + "\"\\s+\"([^\"]*)\""); return m.Success ? m.Groups[1].Value : ""; };
            long flags, gesamt, geladen, zuSchreiben, geschrieben;
            string id = feld("appid");
            if (id == "" || !long.TryParse(feld("StateFlags"), out flags)) return;
            long.TryParse(feld("BytesToDownload"), out gesamt); long.TryParse(feld("BytesDownloaded"), out geladen);
            long.TryParse(feld("BytesToStage"), out zuSchreiben); long.TryParse(feld("BytesStaged"), out geschrieben);
            const long noetig = 2, installiert = 4, pausiert = 512, inArbeit = 256 | 1024, unfertig = 2 | 32 | 128 | 256 | 1024;
            bool arbeit = (flags & inArbeit) != 0 || ((flags & noetig) != 0 && (flags & installiert) == 0);
            Status s = (flags & installiert) != 0 && (flags & unfertig) == 0 ? Status.Fertig
                     : arbeit && (flags & pausiert) != 0 ? Status.Pausiert
                     : arbeit && !an ? Status.ClientAus
                     : arbeit ? Status.Aktiv
                     : (flags & noetig) != 0 ? Status.Geplant : Status.Sonstiges;
            string name = Sauber(feld("name"));
            aus.Add(new Auftrag { Client = "Steam", Id = id, Name = name != "" ? name : "App " + id, Status = s, Gesamt = gesamt, Geladen = geladen, ZuSchreiben = zuSchreiben, Geschrieben = geschrieben, Pfad = datei });
        }

        // --- Xbox ------------------------------------------------------------

        void XboxLesen(List<Auftrag> aus)
        {
            foreach (var e in Xbox.Warteschlange())
            {
                if (!xboxVersion.ContainsKey(e.Id)) { try { xboxVersion[e.Id] = Xbox.Version(e.Id); } catch (Exception) { xboxVersion[e.Id] = ""; } }
                Status s = e.Zustand == "Completed" ? Status.Fertig : e.Zustand == "Canceled" ? Status.Abgebrochen
                         : e.Zustand == "Error" ? Status.Fehler : e.Zustand.StartsWith("Paused") ? Status.Pausiert : Status.Aktiv;
                aus.Add(new Auftrag { Client = "Xbox", Id = e.Id, Name = Sauber(Regex.Replace(e.Id, "_[^_]+$", "")), Status = s, Gesamt = e.Gesamt, Geladen = e.Geladen });
            }
        }

        // --- Epic ------------------------------------------------------------

        string EpicLesen(List<Auftrag> fertige, List<Roh> unfertig)
        {
            string basis = Path.Combine(Umgebung("ProgramData"), @"Epic\EpicGamesLauncher\Data\Manifests");
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var spiele = new Dictionary<string, string>(); var offen = new Dictionary<string, Roh>(); var defekt = new List<string>();
            foreach (string ordner in new[] { basis, basis + @"\Pending" })
            {
                if (!Directory.Exists(ordner)) continue;
                foreach (string datei in Directory.GetFiles(ordner, "*.item"))
                {
                    Dictionary<string, object> j;
                    try { j = json.Deserialize<Dictionary<string, object>>(Lies(datei)); if (j == null) throw new InvalidDataException(); }
                    catch (Exception) { defekt.Add(Path.GetFileName(datei)); continue; }
                    Func<string, string> t = n => { object o; return j.TryGetValue(n, out o) && o != null ? o.ToString() : ""; };
                    string id = t("AppName"), name = t("DisplayName"), ort = t("InstallLocation");
                    if (id == "") continue;
                    if (name == "") name = id;
                    if (t("bIsIncompleteInstall") == "True")
                        offen[id] = new Roh { Id = id, Name = Sauber(name), Stand = (ort != "" && Lokal(ort) ? Suche.Stand(ort + @"\.egstore", "") : "") ?? "" };
                    else spiele[id] = Sauber(name);
                }
            }
            unfertig.AddRange(offen.Values);
            foreach (var s in spiele) if (!offen.ContainsKey(s.Key)) fertige.Add(new Auftrag { Client = "Epic", Id = s.Key, Name = s.Value, Status = Status.Fertig });
            return defekt.Count > 0 ? Txt.S("Datei nicht lesbar: ", "File not readable: ") + string.Join(", ", defekt) : null;
        }

        // --- Ubisoft und EA --------------------------------------------------

        void OrdnerLesen(string client, List<Auftrag> direkte, List<Roh> unfertig)
        {
            bool ea = client == "EA";
            var spiele = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string pf = Umgebung("ProgramFiles"), pf86 = Umgebung("ProgramFiles(x86)");
            foreach (string b in Bibliotheken(false)[client])
            {
                // Direkt im Laufwerksstamm oder in "Programme" nur echte Spieleordner nehmen
                bool stamm = b.Length == 2 || b.Equals(pf, StringComparison.OrdinalIgnoreCase) || b.Equals(pf86, StringComparison.OrdinalIgnoreCase);
                string[] unter;
                try { unter = Directory.GetDirectories(b + @"\"); } catch (DirectoryNotFoundException) { continue; } catch (UnauthorizedAccessException) { continue; }
                foreach (string u in unter)
                {
                    if (stamm)
                    {
                        bool echt;
                        try { echt = ea ? Directory.Exists(u + @"\__Installer") : Directory.EnumerateFileSystemEntries(u, "uplay_*").Any(); } catch (Exception) { echt = false; }
                        if (!echt) continue;
                    }
                    spiele.Add(u);
                }
            }
            foreach (string s in ea ? RegPfade(@"SOFTWARE\EA Games", "Install Dir").Concat(RegPfade(@"SOFTWARE\WOW6432Node\EA Games", "Install Dir"))
                                    : RegPfade(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs", "InstallDir")) spiele.Add(s);
            foreach (string s in spiele)
            {
                string stand = ea ? Suche.Stand(s, "_DiP_STAGED") : Suche.Stand(s + @"\uplay_download", "");
                string name = Sauber(Path.GetFileName(s));
                if (stand == null) direkte.Add(new Auftrag { Client = client, Id = s, Name = name, Status = Status.NichtLesbar, Pfad = s });
                else if (stand != "") unfertig.Add(new Roh { Id = s, Name = name, Stand = stand, Pfad = s });
                else direkte.Add(new Auftrag { Client = client, Id = s, Name = name, Status = Status.Fertig, Pfad = s });
            }
        }

        IEnumerable<string> RegPfade(string schluessel, string wert)
        {
            var aus = new List<string>();
            using (var k = Registry.LocalMachine.OpenSubKey(schluessel))
            {
                if (k == null) return aus;
                foreach (string n in k.GetSubKeyNames())
                {
                    string p = (RegWert(k, n, wert) as string ?? "").Replace('/', '\\').TrimEnd('\\');
                    if (p != "" && Lokal(p) && Directory.Exists(p)) aus.Add(p);
                }
            }
            return aus;
        }

        IEnumerable<string> KonfigOrdner(string ordner, string maske, string muster)
        {
            var aus = new List<string>();
            if (!Directory.Exists(ordner)) return aus;
            foreach (string f in Directory.GetFiles(ordner, maske))
                try
                {
                    foreach (Match m in Regex.Matches(Lies(f), muster))
                    {
                        string p = m.Groups[1].Value.Trim().Trim('"', '\'').Replace('/', '\\').Replace(@"\\", @"\").TrimEnd('\\');
                        if (Lokal(p)) aus.Add(p);
                    }
                }
                catch (IOException) { }
            return aus;
        }

        Dictionary<string, List<string>> Bibliotheken(bool erzwingen)
        {
            if (bibliotheken != null && bibliothekenOrdner == opt.Ordner) return bibliotheken;
            var gefunden = FindeSpiele(erzwingen);
            string lokal = Umgebung("LOCALAPPDATA"), pf86 = Umgebung("ProgramFiles(x86)");
            var ea = new List<string> { Umgebung("ProgramFiles") + @"\EA Games", pf86 + @"\Origin Games" };
            const string eaMuster = @"(?m)^\s*\w+\.downloadinplacedir\s*=\s*([^\r\n]+)";
            ea.AddRange(KonfigOrdner(lokal + @"\Electronic Arts\EA Desktop", "user_*.ini", eaMuster));
            ea.AddRange(KonfigOrdner(Umgebung("ProgramData") + @"\EA Desktop", "machine.ini", eaMuster));
            var ubi = new List<string> { pf86 + @"\Ubisoft\Ubisoft Game Launcher\games" };
            ubi.AddRange(KonfigOrdner(lokal + @"\Ubisoft Game Launcher", "settings.y*ml", @"(?m)^\s*game_installation_path:[ \t]*([^\r\n]+)"));
            foreach (string g in gefunden)
            {
                int i = g.IndexOf('|');
                string eltern = i > 0 ? Path.GetDirectoryName(g.Substring(i + 1)) : null;
                if (eltern != null) (g.StartsWith("EA|") ? ea : ubi).Add(eltern);
            }
            ea.AddRange(EigeneOrdner()); ubi.AddRange(EigeneOrdner());
            Func<List<string>, List<string>> putzen = l => l.Select(p => p.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => Directory.Exists(p + @"\")).ToList();
            bibliotheken = new Dictionary<string, List<string>> { { "EA", putzen(ea) }, { "Ubisoft", putzen(ubi) } };
            bibliothekenOrdner = opt.Ordner;
            return bibliotheken;
        }

        // Durchsucht alle festen Laufwerke; das Ergebnis gilt sieben Tage
        string[] FindeSpiele(bool erzwingen)
        {
            var laufwerke = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToArray();
            string kennung = string.Join(",", laufwerke), datei = Path.Combine(DatenOrdner, "Spieleordner.json");
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            if (!erzwingen)
                try
                {
                    var j = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(datei));
                    var liste = j["Spiele"] as IEnumerable;
                    if (liste != null && !(liste is string) && !(liste is IDictionary) && "" + j["Laufwerke"] == kennung && (DateTime.UtcNow - File.GetLastWriteTimeUtc(datei)).TotalDays < 7)
                        return liste.Cast<object>().Select(o => "" + o).Where(o => o.IndexOf('|') > 0 && Lokal(o.Substring(o.IndexOf('|') + 1))).ToArray();
                }
                catch (Exception) { }
            Melde(() => Txt.S("Suche EA- und Ubisoft-Spiele auf allen Laufwerken ...", "Searching all drives for EA and Ubisoft games ..."));
            double t = Jetzt;
            string[] spiele = Suche.Spiele(laufwerke, 4);
            double dauer = Jetzt - t;
            Melde(() => spiele.Length + Txt.S(" Spiele gefunden, ", " games found, ") + dauer.ToString("0.0", Txt.Kultur) + Txt.S(" Sekunden", " seconds"));
            try
            {
                Directory.CreateDirectory(DatenOrdner);
                File.WriteAllText(datei, json.Serialize(new Dictionary<string, object> { { "Laufwerke", kennung }, { "Spiele", spiele } }));
            }
            catch (Exception e) { Melde(() => Txt.S("Suchergebnis konnte nicht gespeichert werden: ", "The search result could not be saved: ") + e.Message); }
            return spiele;
        }
    }

    // Store-Warteschlange über die Windows-Schnittstelle, ohne zusätzliche Bibliotheken
    static class Xbox
    {
        public class Eintrag { public string Id, Zustand; public long Gesamt, Geladen; }

        static object Neu(string typ, string assembly)
        {
            return Activator.CreateInstance(Type.GetType(typ + ", " + assembly + ", ContentType=WindowsRuntime", true));
        }
        static object Wert(object o, string name) { return o.GetType().GetProperty(name).GetValue(o, null); }

        public static List<Eintrag> Warteschlange()
        {
            var aus = new List<Eintrag>();
            object manager = Neu("Windows.ApplicationModel.Store.Preview.InstallControl.AppInstallManager", "Windows.ApplicationModel.Store.Preview");
            var liste = (IEnumerable)manager.GetType().GetProperty("AppInstallItems").GetValue(manager, null);
            foreach (object e in liste)
            {
                object s = e.GetType().GetMethod("GetCurrentStatus").Invoke(e, null);
                string id = Wert(e, "PackageFamilyName") as string;
                if (string.IsNullOrEmpty(id)) id = "" + Wert(e, "ProductId");
                aus.Add(new Eintrag { Id = id, Zustand = "" + Wert(s, "InstallState"), Gesamt = Convert.ToInt64(Wert(s, "DownloadSizeInBytes")), Geladen = Convert.ToInt64(Wert(s, "BytesDownloaded")) });
            }
            return aus;
        }

        // Version des installierten Pakets, leer wenn nicht installiert
        public static string Version(string familie)
        {
            if (familie.IndexOf('_') < 0) return "";
            object pm = Neu("Windows.Management.Deployment.PackageManager", "Windows.Management.Deployment");
            var liste = (IEnumerable)pm.GetType().GetMethod("FindPackagesForUser", new[] { typeof(string), typeof(string) }).Invoke(pm, new object[] { "", familie });
            foreach (object p in liste)
            {
                object v = Wert(Wert(p, "Id"), "Version");
                return string.Join(".", new[] { "Major", "Minor", "Build", "Revision" }.Select(n => "" + v.GetType().GetField(n).GetValue(v)));
            }
            return "";
        }
    }

    static class Suche
    {
        static readonly HashSet<string> Auslassen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "Windows.old", "Users", "ProgramData", "Recovery", "PerfLogs", "System Volume Information",
            "Common Files", "Windows Kits", "Microsoft Office", "Microsoft Visual Studio", "dotnet",
            "steamapps", "WindowsApps", "XboxGames", "node_modules", ".git"
        };

        // Ein Thread je Laufwerk. Ergebnis: "EA|Pfad" oder "Ubisoft|Pfad"
        public static string[] Spiele(string[] wurzeln, int maxTiefe)
        {
            var treffer = new List<string>();
            var threads = new List<Thread>();
            foreach (string wurzel in wurzeln)
            {
                string w = wurzel;
                var th = new Thread(() => Ordner(new DirectoryInfo(w), 0, maxTiefe, treffer)) { IsBackground = true };
                th.Start(); threads.Add(th);
            }
            foreach (Thread th in threads) th.Join();
            return treffer.ToArray();
        }

        static void Ordner(DirectoryInfo ordner, int tiefe, int maxTiefe, List<string> treffer)
        {
            string p = ordner.FullName, art = null;
            var kinder = new List<DirectoryInfo>();
            try
            {
                if (tiefe == maxTiefe)
                {
                    // Unterste Ebene: nur nach den Merkmalen fragen, nicht alles auflisten
                    if (Directory.Exists(Path.Combine(p, "__Installer"))) art = "EA";
                    if (File.Exists(Path.Combine(p, "uplay_install.state")) || File.Exists(Path.Combine(p, "uplay_install.manifest")) || Directory.Exists(Path.Combine(p, "uplay_download"))) art = "Ubisoft";
                }
                else foreach (FileSystemInfo e in ordner.EnumerateFileSystemInfos())
                {
                    string n = e.Name.ToLowerInvariant();
                    if (n == "uplay_install.state" || n == "uplay_install.manifest" || n == "uplay_download") art = "Ubisoft";
                    else if (n == "__installer" && art == null) art = "EA";
                    var d = e as DirectoryInfo;
                    if (d != null && d.Name[0] != '$' && !Auslassen.Contains(d.Name) && (d.Attributes & FileAttributes.ReparsePoint) == 0) kinder.Add(d);
                }
            }
            catch (Exception) { }
            if (art != null && tiefe > 0) { lock (treffer) treffer.Add(art + "|" + p); return; }
            foreach (DirectoryInfo k in kinder) Ordner(k, tiefe + 1, maxTiefe, treffer);
        }

        // Anzahl, Größe und Änderungszeit der Dateien mit dieser Endung; leer, wenn es keine gibt.
        // null: nichts gefunden, aber nicht alles war lesbar
        public static string Stand(string ordner, string endung)
        {
            long anzahl = 0, bytes = 0, zeit = 0;
            bool fehler = false;
            var offen = new Stack<DirectoryInfo>();
            offen.Push(new DirectoryInfo(ordner));
            while (offen.Count > 0)
            {
                try
                {
                    foreach (FileSystemInfo e in offen.Pop().EnumerateFileSystemInfos())
                    {
                        var d = e as DirectoryInfo;
                        if (d != null)
                        {
                            string n = d.Name.ToLowerInvariant();
                            if (n != "steamapps" && n != "windowsapps" && n != "xboxgames" && (d.Attributes & FileAttributes.ReparsePoint) == 0) offen.Push(d);
                            continue;
                        }
                        if (!e.Name.EndsWith(endung, StringComparison.OrdinalIgnoreCase)) continue;
                        anzahl++;
                        try { bytes += ((FileInfo)e).Length; zeit = Math.Max(zeit, e.LastWriteTimeUtc.Ticks); } catch (IOException) { }
                    }
                }
                catch (DirectoryNotFoundException) { }
                catch (Exception) { fehler = true; }
            }
            return anzahl > 0 ? anzahl + "/" + bytes + "/" + zeit : fehler ? null : "";
        }
    }

    public class Plan { public Guid Guid; public string Name; }

    public static class Plaene
    {
        public static readonly Guid Sparen = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");

        public static List<Plan> Alle()
        {
            var aus = new List<Plan>();
            for (uint i = 0; i < 100; i++)
            {
                byte[] b = new byte[16]; uint n = 16;
                if (Win.PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, i, b, ref n) != 0) break;
                var g = new Guid(b);
                aus.Add(new Plan { Guid = g, Name = Name(g) });
            }
            return aus;
        }
        public static string Name(Guid g)
        {
            uint n = 0;
            Win.PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref n);
            if (n == 0) return g.ToString();
            byte[] b = new byte[n];
            return Win.PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, b, ref n) == 0 ? Encoding.Unicode.GetString(b).TrimEnd('\0') : g.ToString();
        }
        public static Guid? Aktiv()
        {
            IntPtr p;
            if (Win.PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return null;
            try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); } finally { Win.LocalFree(p); }
        }
        public static bool Setze(Guid g) { return Win.PowerSetActiveScheme(IntPtr.Zero, ref g) == 0; }

        public static bool KannSchlafen()
        {
            byte[] c = new byte[256];
            // Bytes 3-5: S1 bis S3, Byte 20: Modern Standby
            return Win.GetPwrCapabilities(c) && (c[3] | c[4] | c[5] | c[20]) != 0;
        }
    }

    static class Win
    {
        const DllImportSearchPath S = DllImportSearchPath.System32;
        [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(S)] public static extern uint SetThreadExecutionState(uint f);
        [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(S)] public static extern IntPtr LocalFree(IntPtr p);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(S)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool GetPwrCapabilities(byte[] c);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(S)] [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool ruhezustand, [MarshalAs(UnmanagedType.U1)] bool erzwingen, [MarshalAs(UnmanagedType.U1)] bool ohneWecken);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(S)] public static extern uint PowerEnumerate(IntPtr r, IntPtr s, IntPtr g, uint art, uint index, byte[] b, ref uint n);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(S)] public static extern uint PowerReadFriendlyName(IntPtr r, ref Guid g, IntPtr s, IntPtr w, byte[] b, ref uint n);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(S)] public static extern uint PowerGetActiveScheme(IntPtr r, out IntPtr g);
        [DllImport("powrprof.dll"), DefaultDllImportSearchPaths(S)] public static extern uint PowerSetActiveScheme(IntPtr r, ref Guid g);
        [DllImport("dwmapi.dll"), DefaultDllImportSearchPaths(S)] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int w, int n);
        [DllImport("user32.dll"), DefaultDllImportSearchPaths(S)] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll"), DefaultDllImportSearchPaths(S)] public static extern bool ShowWindow(IntPtr h, int c);
    }
}
