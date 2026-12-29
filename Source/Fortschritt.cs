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
