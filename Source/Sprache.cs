using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace DownloadWaechter
{
    // Deutsch und Englisch. Wechselnde Texte stehen als Paar im Code, feste Texte aus Fenster.xaml in der Liste unten.
    public static class Txt
    {
        public static volatile bool Englisch;
        public static CultureInfo Kultur { get { return CultureInfo.GetCultureInfo(Englisch ? "en-US" : "de-DE"); } }
        public static string S(string de, string en) { return Englisch ? en : de; }

        // Leer: Windows-Anzeigesprache, bei allem außer Deutsch Englisch
        public static void Setze(string sprache)
        {
            if (sprache == "") sprache = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            Englisch = sprache != "de";
        }

        static readonly Dictionary<string, string> Fest = new Dictionary<string, string> {
            { "Download-Wächter", "Download Watcher" },
            { "Suche nach Downloads", "Looking for downloads" },
            { "Einen Moment ...", "One moment ..." },
            { "Testlauf", "Test run" },
            { "Noch keine Downloads gefunden.", "No downloads found yet." },
            { "Wenn alles fertig ist", "When everything is done" },
            { "Herunterfahren", "Shut down" },
            { "Energie sparen", "Sleep" },
            { "PC anlassen", "Keep PC on" },
            { "Energieplan danach", "Power plan afterwards" },
            { "Überwachung starten", "Start monitoring" },
            { "Weitere Einstellungen", "More settings" },
            { "Verlauf", "History" },
            { "Ohne Schreibaktivität fertig nach", "Finished without write activity after" },
            { "Ohne Schreibaktivität fertig nach, Minuten", "Finished without write activity after, minutes" },
            { "Minuten", "minutes" },
            { "Gilt als Download ab", "Counts as a download from" },
            { "Gilt als Download ab, KB pro Sekunde", "Counts as a download from, KB per second" },
            { "GOG gilt als Download ab", "GOG counts as a download from" },
            { "GOG gilt als Download ab, KB pro Sekunde", "GOG counts as a download from, KB per second" },
            { "Danach auf neue Downloads warten", "Then wait for new downloads" },
            { "Danach auf neue Downloads warten, Sekunden", "Then wait for new downloads, seconds" },
            { "Sekunden", "seconds" },
            { "Countdown zum Abbrechen", "Countdown to cancel" },
            { "Countdown zum Abbrechen, Sekunden", "Countdown to cancel, seconds" },
            { "Zusätzliche Spieleordner, mit ; getrennt (Steam, EA, Ubisoft)", "Additional game folders, separated by ; (Steam, EA, Ubisoft)" },
            { "Zusätzliche Spieleordner", "Additional game folders" },
            { "Laufwerke neu durchsuchen", "Search drives again" },
            { "Beim Herunterfahren auch Programme mit ungespeicherten Daten schließen", "Also close programs with unsaved data when shutting down" },
            { "Testlauf: nichts umstellen und nicht herunterfahren", "Test run: change nothing and do not shut down" },
            { "Alle Downloads sind fertig", "All downloads are finished" },
            { "Abbrechen, PC anlassen", "Cancel, keep PC on" }
        };

        // Merkt sich, wo feste Texte stehen. Jeder Aufruf setzt sie in der aktuellen Sprache.
        public static List<Action> Sammle(DependencyObject wurzel)
        {
            var aus = new List<Action>();
            Sammle(wurzel, aus);
            return aus;
        }
        static void Sammle(DependencyObject o, List<Action> aus)
        {
            foreach (var p in new[] { TextBlock.TextProperty, ContentControl.ContentProperty, Window.TitleProperty, AutomationProperties.NameProperty })
            {
                string de = o.ReadLocalValue(p) as string, en;
                if (de == null || !Fest.TryGetValue(de, out en)) continue;
                string englisch = en;
                var ziel = p;
                aus.Add(() => o.SetValue(ziel, S(de, englisch)));
            }
            foreach (object k in LogicalTreeHelper.GetChildren(o)) { var d = k as DependencyObject; if (d != null) Sammle(d, aus); }
        }
    }
}
