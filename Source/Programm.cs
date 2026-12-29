using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

[assembly: AssemblyTitle("Download-Wächter")]
[assembly: AssemblyProduct("GameLauncher-DownloadWaechter")]
[assembly: AssemblyVersion("1.1.2.0")]
[assembly: AssemblyFileVersion("1.1.2.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace DownloadWaechter
{
    public class Zeile
    {
        public string Name { get; set; }
        public string Rechts { get; set; }
        public string Unten { get; set; }
        public Brush Farbe { get; set; }
        public Brush NameFarbe { get; set; }
        public double Prozent { get; set; }
        public Visibility Balken { get; set; }
    }

    public class Kachel
    {
        public CheckBox Wahl;
        public Ellipse Punkt;
        public TextBlock Stand;
    }

    public class Oberflaeche
    {
        static readonly Brush Text = Pinsel("#ECEEF2"), Leise = Pinsel("#A3ABBA"), Gruen = Pinsel("#4ADE9A"), Gelb = Pinsel("#F5C15C"), Rot = Pinsel("#FF8A80"), Grau = Pinsel("#5A6270");
        static Brush Pinsel(string f) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(f)); b.Freeze(); return b; }

        public readonly Window Fenster;
        readonly Kern kern;
        readonly Dictionary<string, Kachel> kacheln = new Dictionary<string, Kachel>();
        readonly bool kannSchlafen = Plaene.KannSchlafen();
        Schnappschuss letzter;
        Phase phase = Phase.Vorschau;
        bool laden = true, sitzungEndet, warteAufStart;
        Func<string> ergebnis;                                // Ergebnis der letzten Überwachung
        bool ergebnisGut;
        DateTime ergebnisZeit;
        double countdownBis;
        string sprache = "";                            // Eigene Wahl; leer = Windows-Anzeigesprache
        List<Action> festeTexte;
        readonly List<KeyValuePair<DateTime, Func<string>>> verlauf = new List<KeyValuePair<DateTime, Func<string>>>();
        string planVorher;
        readonly Stopwatch uhr = Stopwatch.StartNew();
        readonly DispatcherTimer takt = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };

        T F<T>(string name) where T : class { return (T)Fenster.FindName(name); }
        static string EinstellungsDatei { get { return System.IO.Path.Combine(Kern.DatenOrdner, "Einstellungen.json"); } }

        public Oberflaeche()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fenster.xaml")) Fenster = (Window)XamlReader.Load(s);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("App.ico"))
                Fenster.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Fenster.MaxHeight = SystemParameters.WorkArea.Height;

            var gespeichert = Gespeichert();
            sprache = gespeichert.Sprache;
            Txt.Setze(sprache);
            foreach (string c in Kern.AlleClients) BaueKachel(c);
            Laden(gespeichert);
            festeTexte = Txt.Sammle(Fenster);
            Uebersetze();
            F<RadioButton>("SprDe").Checked += (s, e) => Sprachwahl("de");
            F<RadioButton>("SprEn").Checked += (s, e) => Sprachwahl("en");
            kern = new Kern(Lesen());
            kern.Neu += s => Fenster.Dispatcher.BeginInvoke(new Action(() => Zeige(s)));
            kern.Meldung += t => Fenster.Dispatcher.BeginInvoke(new Action(() => Verlauf(t)));
            kern.Beendet += (t, gut) => Fenster.Dispatcher.BeginInvoke(new Action(() => { ergebnis = t; ergebnisGut = gut; ergebnisZeit = DateTime.Now; warteAufStart = false; Fenster.Topmost = false; if (letzter != null) Zeige(letzter); }));

            F<Button>("Start").Click += (s, e) => StartStopp();
            F<Button>("CAbbrechen").Click += (s, e) => kern.Stoppen();
            F<Button>("Suchen").Click += (s, e) => { kern.NeuSuchen(); F<ToggleButton>("VerlaufKnopf").IsChecked = true; };
            foreach (var paar in new[] { new[] { "MehrKnopf", "Mehr" }, new[] { "VerlaufKnopf", "Verlauf" } })
            {
                var ziel = F<Border>(paar[1]);
                F<ToggleButton>(paar[0]).Checked += (s, e) => ziel.Visibility = Visibility.Visible;
                F<ToggleButton>(paar[0]).Unchecked += (s, e) => ziel.Visibility = Visibility.Collapsed;
            }
            F<TextBox>("VerlaufText").IsVisibleChanged += (s, e) => Fenster.Dispatcher.BeginInvoke(new Action(() => F<TextBox>("VerlaufText").ScrollToEnd()), DispatcherPriority.Background);
            foreach (string n in new[] { "FLeerlauf", "FSchwelle", "FGog", "FRuhe", "FCountdown", "FOrdner" }) F<TextBox>(n).TextChanged += (s, e) => Geaendert();
            foreach (string n in new[] { "AktHerunter", "AktSparen", "AktNichts" }) F<RadioButton>(n).Checked += (s, e) => Geaendert();
            foreach (string n in new[] { "CErzwingen", "CTest" }) { F<CheckBox>(n).Checked += (s, e) => Geaendert(); F<CheckBox>(n).Unchecked += (s, e) => Geaendert(); }
            takt.Tick += (s, e) => F<TextBlock>("CZahl").Text = "" + Math.Max(0, (int)Math.Ceiling(countdownBis - uhr.Elapsed.TotalSeconds));

            Fenster.SourceInitialized += (s, e) => { int an = 1; Win.DwmSetWindowAttribute(new WindowInteropHelper(Fenster).Handle, 20, ref an, 4); };
            Fenster.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape && phase == Phase.Countdown) { kern.Stoppen(); e.Handled = true; } };
            Fenster.Closing += (s, e) =>
            {
                if (phase != Phase.Vorschau && !sitzungEndet &&
                    MessageBox.Show(Fenster, Txt.S("Die Überwachung läuft noch. Wenn du das Fenster schließt, bleibt der PC nach den Downloads an.\n\nTrotzdem schließen?", "Monitoring is still running. If you close this window, the PC stays on after the downloads.\n\nClose anyway?"), Txt.S("Download-Wächter", "Download Watcher"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                Speichern();
                kern.Schliessen();
            };
            laden = false;
            Geaendert();
        }

        public void Los() { kern.Los(); }
        public void SitzungEndet() { sitzungEndet = true; kern.Schliessen(); }

        void BaueKachel(string c)
        {
            var k = new Kachel
            {
                Punkt = new Ellipse { Width = 8, Height = 8, Fill = Grau, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center },
                Stand = new TextBlock { Text = Txt.S("wird geprüft", "checking"), Foreground = Leise, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            var unten = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
            unten.Children.Add(k.Punkt); unten.Children.Add(k.Stand);
            var inhalt = new StackPanel();
            inhalt.Children.Add(new TextBlock { Text = c == "EA" ? "EA app" : c == "Epic" ? "Epic Games" : c == "GOG" ? "GOG Galaxy" : c == "Ubisoft" ? "Ubisoft Connect" : c, FontWeight = FontWeights.SemiBold });
            inhalt.Children.Add(unten);
            k.Wahl = new CheckBox { Content = inhalt, IsChecked = true };
            k.Wahl.Checked += (s, e) => Geaendert(); k.Wahl.Unchecked += (s, e) => Geaendert();
            kacheln[c] = k;
            F<UniformGrid>("Clients").Children.Add(new Border { Background = Pinsel("#1E2128"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 10, 10), Margin = new Thickness(4), Child = k.Wahl });
        }

        // --- Einstellungen ---------------------------------------------------

        static Optionen Gespeichert()
        {
            Optionen o = null;
            try { if (File.Exists(EinstellungsDatei)) o = new JavaScriptSerializer().Deserialize<Optionen>(File.ReadAllText(EinstellungsDatei)); }
            catch (Exception) { }
            o = o ?? new Optionen();
            if (o.Sprache != "de" && o.Sprache != "en") o.Sprache = "";
            return o;
        }

        void Sprachwahl(string s)
        {
            if (laden) return;
            sprache = s;
            Txt.Setze(s);
            Uebersetze();
            Speichern();
            Geaendert();
            kern.Auffrischen();
        }

        // Alle Texte, die Zeige() nicht bei jeder Prüfung neu setzt
        void Uebersetze()
        {
            bool vorher = laden; laden = true;
            foreach (var t in festeTexte) t();
            ZeigeVerlauf();
            F<RadioButton>(Txt.Englisch ? "SprEn" : "SprDe").IsChecked = true;
            foreach (var k in kacheln) AutomationProperties.SetName(k.Value.Wahl, Txt.Englisch ? "Monitor " + k.Key : k.Key + " überwachen");
            if (!kannSchlafen) F<RadioButton>("AktSparen").ToolTip = Txt.S("Dieser PC unterstützt keinen Energiesparmodus.", "This PC does not support sleep.");
            var wahl = F<ComboBox>("PlanWahl");
            var aktiv = Plaene.Aktiv();
            // Während der Überwachung ist der Sparplan aktiv, dann den bisherigen Namen behalten
            if (phase == Phase.Vorschau || planVorher == null) planVorher = aktiv != null ? " (" + Plaene.Name(aktiv.Value) + ")" : "";
            int i = wahl.SelectedIndex;
            ((ComboBoxItem)wahl.Items[0]).Content = Txt.S("Wie bisher", "Same as before") + planVorher;
            wahl.SelectedIndex = -1; wahl.SelectedIndex = i;    // Sonst zeigt das Feld weiter den alten Text
            laden = vorher;
        }

        void Laden(Optionen o)
        {
            F<TextBox>("FLeerlauf").Text = "" + o.LeerlaufSekunden / 60;
            F<TextBox>("FSchwelle").Text = "" + o.SchwelleKBs;
            F<TextBox>("FGog").Text = "" + o.SchwelleGogKBs;
            F<TextBox>("FRuhe").Text = "" + o.RuheSekunden;
            F<TextBox>("FCountdown").Text = "" + o.CountdownSekunden;
            F<TextBox>("FOrdner").Text = o.Ordner ?? "";
            F<CheckBox>("CErzwingen").IsChecked = o.Erzwingen;
            // Der Testlauf wird nicht gemerkt, sonst fährt der PC später unerwartet nicht herunter
            F<CheckBox>("CTest").IsChecked = false;
            foreach (var k in kacheln) k.Value.Wahl.IsChecked = o.Clients == null || o.Clients.Count == 0 || o.Clients.Contains(k.Key);

            var sparen = F<RadioButton>("AktSparen");
            if (!kannSchlafen) sparen.IsEnabled = false;
            F<RadioButton>(o.Aktion == Aktion.Nichts ? "AktNichts" : o.Aktion == Aktion.Energiesparen && kannSchlafen ? "AktSparen" : "AktHerunter").IsChecked = true;

            var wahl = F<ComboBox>("PlanWahl");
            wahl.Items.Add(new ComboBoxItem { Tag = "" });      // Text setzt Uebersetze()
            foreach (var p in Plaene.Alle()) wahl.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Guid.ToString() });
            wahl.SelectedItem = wahl.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == (o.PlanDanach ?? "")) ?? wahl.Items[0];
        }

        static bool Zahl(TextBox t, int min, int max, out int wert)
        {
            bool gut = int.TryParse(t.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out wert) && wert >= min && wert <= max;
            t.Tag = gut ? null : "falsch";
            return gut;
        }

        // null, wenn ein Feld ungültig ist
        Optionen Lesen()
        {
            int leerlauf, schwelle, gog, ruhe, countdown;
            string f = null;
            if (!Zahl(F<TextBox>("FLeerlauf"), 1, 120, out leerlauf)) f = Txt.S("Fertig nach: 1 bis 120 Minuten.", "Finished after: 1 to 120 minutes.");
            if (!Zahl(F<TextBox>("FSchwelle"), 1, 100000, out schwelle)) f = Txt.S("Mindestrate: 1 bis 100000 KB/s.", "Minimum rate: 1 to 100000 KB/s.");
            if (!Zahl(F<TextBox>("FGog"), 1, 100000, out gog)) f = Txt.S("Mindestrate für GOG: 1 bis 100000 KB/s.", "Minimum rate for GOG: 1 to 100000 KB/s.");
            if (!Zahl(F<TextBox>("FRuhe"), 0, 3600, out ruhe)) f = Txt.S("Warten auf neue Downloads: 0 bis 3600 Sekunden.", "Wait for new downloads: 0 to 3600 seconds.");
            if (!Zahl(F<TextBox>("FCountdown"), 5, 3600, out countdown)) f = Txt.S("Countdown: 5 bis 3600 Sekunden.", "Countdown: 5 to 3600 seconds.");
            var t = F<TextBlock>("FeldFehler");
            t.Text = f ?? ""; t.Visibility = f == null ? Visibility.Collapsed : Visibility.Visible;
            if (f != null) return laden ? new Optionen() : null;
            return new Optionen
            {
                LeerlaufSekunden = leerlauf * 60, SchwelleKBs = schwelle, SchwelleGogKBs = gog, RuheSekunden = ruhe, CountdownSekunden = countdown,
                Aktion = F<RadioButton>("AktNichts").IsChecked == true ? Aktion.Nichts : F<RadioButton>("AktSparen").IsChecked == true ? Aktion.Energiesparen : Aktion.Herunterfahren,
                PlanDanach = (string)((ComboBoxItem)F<ComboBox>("PlanWahl").SelectedItem).Tag,
                Erzwingen = F<CheckBox>("CErzwingen").IsChecked == true, Test = F<CheckBox>("CTest").IsChecked == true,
                Ordner = F<TextBox>("FOrdner").Text.Trim(), Sprache = sprache,
                Clients = kacheln.Where(k => k.Value.Wahl.IsChecked == true).Select(k => k.Key).ToList()
            };
        }

        void Speichern()
        {
            var o = Lesen();
            if (o == null) return;
            try { Directory.CreateDirectory(Kern.DatenOrdner); File.WriteAllText(EinstellungsDatei, new JavaScriptSerializer().Serialize(o)); }
            catch (Exception e) { Verlauf(() => Txt.S("Einstellungen konnten nicht gespeichert werden: ", "Settings could not be saved: ") + e.Message); }
        }

        void Geaendert()
        {
            if (laden) return;
            var o = Lesen();
            if (o != null && phase == Phase.Vorschau) kern.Einstellen(o);
            var h = F<TextBlock>("Sperrhinweis");
            h.Visibility = F<RadioButton>("AktHerunter").IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            h.Text = F<CheckBox>("CErzwingen").IsChecked == true
                ? Txt.S("Das Herunterfahren wird immer erzwungen. Nicht gespeicherte Daten in offenen Programmen gehen dabei verloren.", "Shutdown is always forced. Unsaved data in open programs will be lost.")
                : Txt.S("Ist der PC gesperrt, wird das Herunterfahren erzwungen. Nicht gespeicherte Daten in offenen Programmen gehen dann verloren.", "If the PC is locked, shutdown is forced. Unsaved data in open programs will then be lost.");
            if (letzter != null) Zeige(letzter);
        }

        void StartStopp()
        {
            if (phase != Phase.Vorschau) { kern.Stoppen(); return; }
            var o = Lesen();
            if (o == null) return;
            Speichern();
            ergebnis = null; warteAufStart = true;
            kern.Starten(o);
            if (letzter != null) Zeige(letzter);
        }

        void Verlauf(Func<string> text)
        {
            verlauf.Add(new KeyValuePair<DateTime, Func<string>>(DateTime.Now, text));
            if (verlauf.Count > 500) verlauf.RemoveRange(0, 250);
            ZeigeVerlauf();
        }

        // Baut den Verlauf neu auf, damit auch ältere Einträge die Sprache wechseln
        void ZeigeVerlauf()
        {
            var t = F<TextBox>("VerlaufText");
            t.Text = string.Join("\r\n", verlauf.Select(v => v.Key.ToString("HH:mm:ss") + "  " + v.Value()));
            t.ScrollToEnd();
        }

        // --- Anzeige ---------------------------------------------------------

        static string Groesse(long b) { return b >= 1L << 30 ? (b / 1073741824.0).ToString("0.0", Txt.Kultur) + " GB" : (b / 1048576.0).ToString("0") + " MB"; }
        static string Tempo(double r) { return (r / 1048576.0).ToString("0.0", Txt.Kultur) + " MB/s"; }

        public void Zeige(Schnappschuss s)
        {
            bool vorherCountdown = phase == Phase.Countdown;
            letzter = s; phase = s.Phase;
            if (phase != Phase.Vorschau) warteAufStart = false;
            var o = Lesen();
            var grenzen = o ?? new Optionen();

            foreach (var c in s.Clients)
            {
                var k = kacheln[c.Name];
                bool an = k.Wahl.IsChecked == true;
                bool schreibt = c.Name != "Steam" && c.Rate >= grenzen.Schwelle(c.Name) && c.Aktiv;
                k.Stand.Text = !an ? Txt.S("nicht überwacht", "not monitored") : c.Fehler != null ? Txt.S("nicht lesbar", "not readable") : schreibt ? Txt.S("lädt, ", "active, ") + Tempo(c.Rate) : c.Aktiv ? (c.Name == "Steam" ? Txt.S("lädt", "active") : Txt.S("gerade ruhig", "quiet right now")) : c.Laeuft ? Txt.S("kein Download", "no download") : Txt.S("läuft nicht", "not running");
                k.Punkt.Fill = !an ? Grau : c.Fehler != null ? Rot : c.Aktiv ? Gruen : c.Laeuft ? Leise : Grau;
                k.Wahl.ToolTip = an && c.Fehler != null ? c.Fehler : null;
            }

            var zeilen = new List<Zeile>();
            foreach (var a in s.Auftraege.Where(a => kacheln[a.Client].Wahl.IsChecked == true).OrderBy(a => a.Status == Status.Aktiv ? 0 : s.Beobachtet.Contains(a.Schluessel) ? 1 : 2).ThenBy(a => a.Name, StringComparer.CurrentCulture))
            {
                bool dabei = s.Beobachtet.Contains(a.Schluessel) || a.Status == Status.Aktiv;
                var z = new Zeile { Name = a.Name, NameFarbe = dabei ? Text : Leise, Balken = Visibility.Collapsed };
                switch (a.Status)
                {
                    case Status.Aktiv: z.Rechts = a.Hinweis != null ? Txt.S("Ruhig", "Quiet") : Txt.S("Lädt", "Downloading"); z.Farbe = a.Hinweis != null ? Gelb : Gruen; break;
                    case Status.Fertig: z.Rechts = Txt.S("Fertig", "Finished"); z.Farbe = Gruen; break;
                    case Status.Pausiert: z.Rechts = Txt.S("Pausiert", "Paused"); z.Farbe = Gelb; break;
                    case Status.Geplant: z.Rechts = Txt.S("Geplant", "Scheduled"); z.Farbe = Leise; break;
                    case Status.Fehler: z.Rechts = Txt.S("Fehler", "Error"); z.Farbe = Rot; break;
                    case Status.KeinInternet: z.Rechts = Txt.S("Kein Internet", "No internet"); z.Farbe = Gelb; break;
                    case Status.ClientAus: z.Rechts = Txt.S("Steam läuft nicht", "Steam not running"); z.Farbe = Gelb; break;
                    default: z.Rechts = Txt.S("Nicht lesbar", "Not readable"); z.Farbe = Rot; break;
                }
                var stand = s.Clients.First(c => c.Name == a.Client);
                var teile = new List<string> { a.Client };
                if (a.Status == Status.Aktiv && a.Hinweis != null) teile.Add(a.Hinweis);
                else if (a.Status == Status.Aktiv && a.Client != "Steam" && stand.Rate >= grenzen.Schwelle(a.Client)) teile.Add(Tempo(stand.Rate));
                if (a.Gesamt > 0 && a.Status != Status.Fertig)
                {
                    teile.Add((a.Geschaetzt ? Txt.S("ca. ", "approx. ") : "") + Groesse(a.Geladen) + Txt.S(" von ", " of ") + Groesse(a.Gesamt));
                    z.Prozent = Math.Min(100, 100.0 * a.Geladen / a.Gesamt); z.Balken = dabei ? Visibility.Visible : Visibility.Collapsed;
                }
                if (!dabei) teile.Add(Txt.S("wird nicht abgewartet", "not waited for"));
                z.Unten = string.Join("  ·  ", teile);
                zeilen.Add(z);
            }
            F<ItemsControl>("Liste").ItemsSource = zeilen;
            var leer = F<TextBlock>("Leer");
            leer.Visibility = zeilen.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            leer.Text = s.VollGemessen ? Txt.S("Kein Download gefunden. Starte einen in deinem Launcher, er erscheint hier von selbst.", "No download found. Start one in your launcher and it will show up here.") : Txt.S("Messe Schreibaktivität, das dauert bis zu 15 Sekunden.", "Measuring write activity, this takes up to 15 seconds.");

            int aktiv = s.Auftraege.Count(a => a.Status == Status.Aktiv && kacheln[a.Client].Wahl.IsChecked == true);
            bool laeuft = phase != Phase.Vorschau;
            string aktion = F<RadioButton>("AktNichts").IsChecked == true ? Txt.S("bleibt der PC an", "the PC stays on") : F<RadioButton>("AktSparen").IsChecked == true ? Txt.S("geht der PC in den Energiesparmodus", "the PC goes to sleep") : Txt.S("fährt der PC herunter", "the PC shuts down");
            string kopf, unter;
            if (laeuft)
            {
                kopf = s.RuheRest > 0 ? Txt.S("Alles fertig, prüfe noch kurz", "All done, checking once more") : Txt.S("Überwachung läuft", "Monitoring");
                unter = s.RuheRest > 0 ? Txt.S("Startet in ", "If no new download starts within ") + Math.Ceiling(s.RuheRest) + Txt.S(" Sekunden kein neuer Download, ", " seconds, ") + aktion + "."
                      : Txt.S("Danach ", "When everything is done, ") + aktion + Txt.S(". Bis dahin bleibt der Standby gesperrt.", ". Standby is blocked until then.");
                if (s.Test) unter = unter.TrimEnd('.') + Txt.S(" (nur Testlauf).", " (test run only).");
            }
            else if (ergebnis != null && (aktiv == 0 || (DateTime.Now - ergebnisZeit).TotalSeconds < 20))
            {
                kopf = ergebnisGut ? Txt.S("Downloads fertig", "Downloads finished") : Txt.S("Nicht mehr überwacht", "No longer monitoring");
                unter = ergebnis() + " (" + ergebnisZeit.ToString("HH:mm") + Txt.S(" Uhr)", ")");
            }
            else if (aktiv > 0) { kopf = aktiv == 1 ? Txt.S("1 Download läuft", "1 download running") : aktiv + Txt.S(" Downloads laufen", " downloads running"); unter = Txt.S("Starte die Überwachung, danach ", "Start monitoring. When everything is done, ") + aktion + "."; }
            else { kopf = s.VollGemessen ? Txt.S("Kein aktiver Download", "No active download") : Txt.S("Suche nach Downloads", "Looking for downloads"); unter = Txt.S("Die Überwachung lässt sich starten, sobald etwas lädt.", "You can start monitoring as soon as something is downloading."); }
            if (!laeuft && o == null) unter = Txt.S("Bitte zuerst die rot markierte Angabe unter Weitere Einstellungen korrigieren.", "Please correct the value marked in red under More settings first.");
            F<TextBlock>("Kopf").Text = kopf; F<TextBlock>("Unterzeile").Text = unter;
            Fenster.Title = (laeuft ? kopf + " – " : "") + Txt.S("Download-Wächter", "Download Watcher");
            F<Border>("TestMarke").Visibility = F<CheckBox>("CTest").IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            var knopf = F<Button>("Start");
            knopf.Content = laeuft ? Txt.S("Überwachung beenden", "Stop monitoring") : warteAufStart ? Txt.S("Startet ...", "Starting ...") : Txt.S("Überwachung starten", "Start monitoring");
            knopf.Background = laeuft ? Pinsel("#2B303A") : Pinsel("#7DB4FF");
            knopf.IsEnabled = laeuft || (aktiv > 0 && o != null && !warteAufStart);
            knopf.Foreground = !knopf.IsEnabled ? Leise : laeuft ? Text : Pinsel("#10141B");
            F<StackPanel>("Auswahl").IsEnabled = !laeuft;
            F<StackPanel>("MehrInhalt").IsEnabled = !laeuft;
            F<UniformGrid>("Clients").IsEnabled = !laeuft;

            var unsicher = s.Auftraege.Where(a => a.Id == "*" && (a.Client == "GOG" || a.Client == "Xbox") && kacheln[a.Client].Wahl.IsChecked == true).Select(a => a.Client).Distinct().ToList();
            var w = F<TextBlock>("Warnung");
            bool warnen = unsicher.Count > 0 && F<RadioButton>("AktNichts").IsChecked != true;
            w.Visibility = warnen ? Visibility.Visible : Visibility.Collapsed;
            if (warnen) w.Text = Txt.S("Bei ", "For ") + string.Join(Txt.S(" und ", " and "), unsicher) + Txt.S(" ist nur sichtbar, ob Daten geschrieben werden. Ein pausierter oder hängender Download gilt deshalb nach ", ", the app can only see whether data is being written. A paused or stalled download therefore counts as finished after ") + (grenzen.LeerlaufSekunden == 60 ? Txt.S("1 Minute", "1 minute") : grenzen.LeerlaufSekunden / 60 + Txt.S(" Minuten", " minutes")) + Txt.S(" als fertig.", ".");

            F<Grid>("Countdown").Visibility = phase == Phase.Countdown ? Visibility.Visible : Visibility.Collapsed;
            F<ScrollViewer>("Inhalt").IsEnabled = phase != Phase.Countdown;
            if (phase == Phase.Countdown)
            {
                countdownBis = uhr.Elapsed.TotalSeconds + s.CountdownRest;
                F<TextBlock>("CZahl").Text = "" + (int)Math.Ceiling(s.CountdownRest);
                F<TextBlock>("CText").Text = (F<RadioButton>("AktSparen").IsChecked == true ? Txt.S("Der PC geht gleich in den Energiesparmodus.", "The PC is about to go to sleep.") : Txt.S("Der PC fährt gleich herunter.", "The PC is about to shut down.")) + (s.Test ? Txt.S(" (Nur Testlauf, es passiert nichts.)", " (Test run only, nothing will happen.)") : "");
                if (!vorherCountdown)
                {
                    takt.Start();
                    if (Fenster.WindowState == WindowState.Minimized) Fenster.WindowState = WindowState.Normal;
                    Fenster.Topmost = true; Fenster.Activate();
                    F<Button>("CAbbrechen").Focus();
                    System.Media.SystemSounds.Exclamation.Play();
                }
            }
            else if (vorherCountdown) { takt.Stop(); Fenster.Topmost = false; }
        }
    }

    static class Programm
    {
        [STAThread]
        static void Main()
        {
            Txt.Setze("");
            bool erster;
            using (var sperre = new Mutex(true, @"Local\GameLauncher-DownloadWaechter-App", out erster))
            {
                if (!erster)
                {
                    foreach (var p in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
                        if (p.Id != Process.GetCurrentProcess().Id && p.MainWindowHandle != IntPtr.Zero) { Win.ShowWindow(p.MainWindowHandle, 9); Win.SetForegroundWindow(p.MainWindowHandle); }
                    return;
                }
                try
                {
                    var app = new Application();
                    var o = new Oberflaeche();
                    app.SessionEnding += (s, e) => o.SitzungEndet();
                    o.Fenster.Loaded += (s, e) => o.Los();
                    app.Run(o.Fenster);
                }
                catch (Exception e) { MessageBox.Show(Txt.S("Der Download-Wächter musste beendet werden:\n\n", "Download Watcher had to close:\n\n") + e.Message, Txt.S("Download-Wächter", "Download Watcher"), MessageBoxButton.OK, MessageBoxImage.Error); }
            }
        }
    }
}
