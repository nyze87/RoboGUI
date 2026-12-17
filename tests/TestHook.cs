// Nur im Test-Build (build.ps1 -Test). Startet einen Auftrag ohne Bedienung, macht Bilder und gibt den Endstand aus.
// Aufruf: RobocopyGui.Test.exe <auftrag.rcjob> <bildpräfix> [list] [ja|nein] [stop=<s>] [pause=<s>] [light] [setup]
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RobocopyGui
{
    static class TestHook
    {
        public static bool Light { get { return Environment.GetCommandLineArgs().Contains("light"); } }
        static Ui ui; static string prefix; static int n;

        public static void Attach(Ui u, string[] a)
        {
            ui = u; prefix = a[1];
            u.W.WindowStartupLocation = WindowStartupLocation.Manual; u.W.Left = -6000; u.W.Top = 0; u.W.ShowInTaskbar = false; u.W.ShowActivated = false;
            u.W.Loaded += async (s, e) =>
            {
                try { await Go(a); } catch (Exception ex) { Console.Error.WriteLine(ex); Environment.Exit(98); }
                Environment.Exit(0);
            };
        }

        static string Arg(string[] a, string k) { var x = a.FirstOrDefault(s => s.StartsWith(k + "=")); return x == null ? null : x.Substring(k.Length + 1); }

        static async Task Go(string[] a)
        {
            await Task.Delay(400);
            if (a.Contains("setup")) { Shot(); return; }
            var t = ui.Begin(a.Contains("list"));
            string stop = Arg(a, "stop"), pause = Arg(a, "pause"); var sw = System.Diagnostics.Stopwatch.StartNew(); double next = 1.5; bool paused = false, stopped = false;
            while (!t.IsCompleted)
            {
                await Task.Delay(50);
                if (ui.DialogOpen) { Out("DIALOG " + Text("DlgTitle") + " | " + Text("DlgText").Replace("\n", " ")); Shot(); ui.CloseDlg(stopped || !a.Contains("nein")); }
                if (pause != null && !paused && sw.Elapsed.TotalSeconds > double.Parse(pause, System.Globalization.CultureInfo.InvariantCulture)) { paused = true; Click("Pause"); await Task.Delay(1500); var x = Text("Amount"); await Task.Delay(1500); Out("PAUSE steht: " + (x == Text("Amount")) + " " + x); Shot(); Click("Pause"); }
                if (stop != null && !stopped && sw.Elapsed.TotalSeconds > double.Parse(stop, System.Globalization.CultureInfo.InvariantCulture)) { stopped = true; Click("Stop"); }
                if (sw.Elapsed.TotalSeconds > next) { next *= 2.5; Out("LIVE " + string.Join(" | ", new[] { "State", "Percent", "Amount", "Eta", "Speed", "FileName", "FilePct" }.Select(Text))); Shot(); }
            }
            await Task.Delay(300); Shot();
            foreach (var k in new[] { "State", "StateSub", "Amount", "Eta", "Speed", "VCopied", "SCopied", "VSkipped", "SSkipped", "LExtra", "VExtra", "SExtra", "VError" }) Out(k + ": " + Text(k));
            var err = ((RadioButton)ui.W.FindName("FError")); err.IsChecked = true;
            foreach (Entry x in ((ListView)ui.W.FindName("List")).ItemsSource ?? new Entry[0]) Out("ERR " + x.Status + " | " + x.Path + " | " + x.Reason);
            foreach (var f in new[] { "FCopied", "FSkipped", "FExtra", "FFolder" }) { ((RadioButton)ui.W.FindName(f)).IsChecked = true; foreach (Entry x in (((ListView)ui.W.FindName("List")).ItemsSource ?? new Entry[0]).Cast<Entry>().Take(8)) Out(f + " " + x.Status + " | " + x.Path + " | " + x.SizeText + " | " + x.Reason); }
        }

        static void Out(string s) { File.AppendAllText(prefix + "out.txt", s + "\r\n"); }
        static string Text(string k) { return ((TextBlock)ui.W.FindName(k)).Text; }
        static void Click(string k) { ((Button)ui.W.FindName(k)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
        static void Shot()
        {
            ui.W.UpdateLayout(); var c = (FrameworkElement)ui.W.Content; var b = new RenderTargetBitmap((int)c.ActualWidth, (int)c.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var v = new DrawingVisual(); using (var d = v.RenderOpen()) { d.DrawRectangle(ui.W.Background, null, new Rect(0, 0, c.ActualWidth, c.ActualHeight)); d.DrawRectangle(new VisualBrush(c) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, c.ActualWidth, c.ActualHeight) }, null, new Rect(0, 0, c.ActualWidth, c.ActualHeight)); }
            b.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(prefix + (n++) + ".png")) e.Save(f);
        }
    }
}
