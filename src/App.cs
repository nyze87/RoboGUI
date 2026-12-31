using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("RoboGUI")]
[assembly: AssemblyProduct("RoboGUI")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)] // never load system libraries from the program folder

namespace RoboGui
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // Started by the Windows Task Scheduler: no window, no questions.
            var task = args.FirstOrDefault(a => a.StartsWith(Scheduler.Switch, StringComparison.Ordinal));
            if (task != null) return Unattended.Execute(task.Substring(Scheduler.Switch.Length));

            var app = new Application();
            app.DispatcherUnhandledException += (s, e) =>
            {
#if TEST
                Console.Error.WriteLine(e.Exception); Environment.Exit(99);
#endif
                MessageBox.Show(e.Exception.Message, L.T("Unexpected error"), MessageBoxButton.OK, MessageBoxImage.Error); e.Handled = true;
            };
            var ui = new Ui(args.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a)));
#if TEST
            TestHook.Attach(ui, args);
#endif
            return app.Run(ui.W);
        }
    }

    public partial class Ui
    {
        public readonly Window W;
        static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        static readonly string LastFile = Path.Combine(AppData, "RoboGUI", "lastjob.xml");
        static readonly string[] OldLastFiles = { Path.Combine(AppData, "RoboGUI", "letzter-auftrag.xml"), Path.Combine(AppData, "RobocopyGui", "letzter-auftrag.xml") }; // up to 1.1.1 and up to 1.1
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        readonly SpeedChart chart = new SpeedChart();
        readonly Ring ring = new Ring();
        readonly bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        enum Phase { Idle, Scan, Copy, List, Done }
        Phase phase = Phase.Idle;
        Run run;                 // the current or most recent run
        Totals plan;             // result of the pre-count
        bool skipScan, userStop, loading;
        DateTime started, ended;
        readonly Stopwatch clock = new Stopwatch();
        readonly Queue<Tuple<double, double, double>> samples = new Queue<Tuple<double, double, double>>();
        double etaSmooth, lastChart; int shownVersion = -1; double lastList;
        Kind filter = Kind.Copied; bool raw;

        T F<T>(string n) where T : class { return W.FindName(n) as T; }
        TextBlock Txt(string n) { return F<TextBlock>(n); }
        Button Btn(string n) { return F<Button>(n); }
        TextBox Box(string n) { return F<TextBox>(n); }
        CheckBox Chk(string n) { return F<CheckBox>(n); }
        static void Show(UIElement e, bool v) { e.Visibility = v ? Visibility.Visible : Visibility.Collapsed; }
        Brush B(string n) { return (Brush)W.Resources[n]; }

        class Opt { public string Text; public object Value; public override string ToString() { return Text; } }
        void Fill(string n, params object[] kv) { var c = F<ComboBox>(n); for (int i = 0; i < kv.Length; i += 2) c.Items.Add(new Opt { Text = L.T((string)kv[i]), Value = kv[i + 1] }); }
        object Sel(string n) { var o = F<ComboBox>(n).SelectedItem as Opt; return o == null ? null : o.Value; }
        void Pick(string n, object v)
        {
            var c = F<ComboBox>(n); var o = c.Items.Cast<Opt>().FirstOrDefault(x => x.Value.Equals(v));
            if (o == null) { o = new Opt { Text = v.ToString(), Value = v }; c.Items.Add(o); }
            c.SelectedItem = o;
        }

        public Ui(string jobFile)
        {
            using (var s = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"), Encoding.UTF8)) W = (Window)XamlReader.Parse(L.Xaml(s.ReadToEnd()));
            ApplyTheme(); F<Image>("Logo").Source = System.Windows.Media.Imaging.BitmapFrame.Create(Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png"), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            F<Border>("ChartHost").Child = chart; chart.Ui = this;
            F<Border>("RingHost").Child = ring; ring.SetResourceReference(Ring.TrackProperty, "TrackBg"); ring.Foreground = B("Accent");
            Btn("WinMin").Click += (s, e) => W.WindowState = WindowState.Minimized;
            Btn("WinMax").Click += (s, e) => W.WindowState = W.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            Btn("WinClose").Click += (s, e) => W.Close();
            // Without the standard frame, a maximized window extends a few pixels beyond the screen.
            W.StateChanged += (s, e) => { bool m = W.WindowState == WindowState.Maximized; F<Grid>("Root").Margin = new Thickness(m ? 7 : 0); Btn("WinMax").Content = m ? "\uE923" : "\uE922"; };
            W.TaskbarItemInfo = new TaskbarItemInfo();
            W.Height = Math.Min(W.Height, SystemParameters.WorkArea.Height); W.Width = Math.Min(W.Width, SystemParameters.WorkArea.Width);

            Fill("Threads", "1 file at a time", 1, "4 files", 4, "8 files (default)", 8, "16 files", 16, "32, for many small files", 32, "64 files", 64, "128 files", 128);
            Fill("CopyFlags", "Do not copy", "DAT", "NTFS permissions (/SEC)", "DATS", "Everything incl. owner (/COPYALL)", "DATSOU");
            Fill("Access", "Normal", "", "Restartable (/Z)", "Z", "Backup mode (/B)", "B", "Restartable + backup (/ZB)", "ZB");
            Fill("Preset", "Choose a preset…", 0, "Default", 1, "Backup without deleting", 2, "Move to a new NAS", 3, "Many small files", 4, "Large files (VMs, backups)", 5);
            F<ComboBox>("Preset").SelectedIndex = 0;

            foreach (var n in new[] { "Source", "Target", "Files", "ExcludeFiles", "ExcludeDirs", "MaxAgeDays", "Retries", "Wait", "Extra", "LogFile", "BrakePercent" }) Box(n).TextChanged += (s, e) => Changed();
            foreach (var n in new[] { "Subdirs", "EmptyDirs", "SkipOlder", "SkipJunctions", "DirTimes", "Unbuffered", "FatTimes", "Compress", "Prescan", "LogEnabled", "LogAppend", "Brake" }) { Chk(n).Checked += (s, e) => Changed(); Chk(n).Unchecked += (s, e) => Changed(); }
            foreach (var n in new[] { "ModeCopy", "ModeMirror", "ModeMove" }) F<RadioButton>(n).Checked += (s, e) => Changed();
            foreach (var n in new[] { "Threads", "CopyFlags", "Access" }) F<ComboBox>(n).SelectionChanged += (s, e) => Changed();
            F<ComboBox>("Preset").SelectionChanged += (s, e) => { var v = (int)(Sel("Preset") ?? 0); if (v > 0) ApplyPreset(v); };

            F<RadioButton>("TabSetup").Checked += (s, e) => Page("SetupPage");
            F<RadioButton>("TabStatus").Checked += (s, e) => Page("StatusPage");
            F<RadioButton>("TabHistory").Checked += (s, e) => Page("HistoryPage"); F<RadioButton>("TabSchedule").Checked += (s, e) => Page("SchedulePage");
            InitPages();
            Filter("FCopied", Kind.Copied); Filter("FSkipped", Kind.Skipped); Filter("FExtra", Kind.Extra); Filter("FFolder", Kind.Folder); Filter("FError", Kind.Error);
            F<RadioButton>("FRaw").Checked += (s, e) => { raw = true; RefreshList(true); };

            Btn("BrowseSource").Click += (s, e) => Browse("Source", L.T("Select source folder"));
            Btn("BrowseTarget").Click += (s, e) => Browse("Target", L.T("Select target folder"));
            Btn("BrowseLog").Click += (s, e) =>
            {
                var d = new SaveFileDialog { Filter = L.T("Log file|*.log;*.txt|All files|*.*"), FileName = "robocopy.log", OverwritePrompt = false };
                if (d.ShowDialog(W) == true) { Box("LogFile").Text = d.FileName; Chk("LogEnabled").IsChecked = true; }
            };
            Drop("Source"); Drop("Target");
            Btn("CopyCmd").Click += (s, e) => Clip(Box("CmdText").Text, Btn("CopyCmd"));
            Btn("CopyReport").Click += (s, e) => Clip(Report(), Btn("CopyReport"));
            Btn("Start").Click += async (s, e) => await Begin(false); // raised by HoldToConfirm, never by a plain click
            new HoldToConfirm(W, Btn("Start"), HoldSeconds);
            Btn("DlgHold").Click += (s, e) => CloseDlg(true); new HoldToConfirm(W, Btn("DlgHold"), HoldSeconds);
            Btn("DryRun").Click += async (s, e) => await Begin(true);
            Btn("Stop").Click += async (s, e) =>
            {
                if (phase == Phase.Copy && !await Ask(L.T("Really stop?"), L.T("Robocopy keeps running while you decide. Files already copied stay in the target, and a new run continues from there."), L.T("Stop"), L.T("Keep running"))) return;
                userStop = true; if (run != null) run.Stop();
            };
            Btn("Skip").Click += (s, e) => { skipScan = true; if (phase == Phase.Scan) run.Stop(); };
            Btn("Pause").Click += (s, e) => { if (run == null) return; run.TogglePause(); samples.Clear(); etaSmooth = 0; Btn("Pause").Content = L.T(run.Paused ? "Resume" : "Pause"); Btn("Pause").Tag = run.Paused ? "\uE768" : "\uE769"; Tick(); };
            Btn("OpenTarget").Click += (s, e) => Explorer(Cmd.CleanPath(run.Job.Target), false);
            Btn("OpenLog").Click += (s, e) => OpenLogFile(run.Job.LogFile);
            Btn("Open").Click += async (s, e) =>
            {
                var d = new OpenFileDialog { Filter = L.T("Robocopy job|*.rcjob|All files|*.*") };
                if (d.ShowDialog(W) != true) return;
                string err = null; try { ToForm(Job.Load(d.FileName)); } catch (Exception ex) { err = ex.Message; }
                if (err != null) await Ask(L.T("Cannot open the job"), err, "OK", null);
            };
            Btn("Save").Click += async (s, e) =>
            {
                var d = new SaveFileDialog { Filter = L.T("Robocopy job|*.rcjob"), FileName = L.T("Job") + ".rcjob" };
                if (d.ShowDialog(W) != true) return;
                string err = null; try { FromForm().Save(d.FileName); } catch (Exception ex) { err = ex.Message; }
                if (err != null) await Ask(L.T("Saving failed"), err, "OK", null);
            };
            Btn("AdminBtn").Click += (s, e) => RestartAsAdmin();
            Txt("AdminText").Text = admin ? L.T("Running as administrator") : ""; Show(Btn("AdminBtn"), !admin);
            Btn("DlgOk").Click += (s, e) => CloseDlg(true); Btn("DlgCancel").Click += (s, e) => CloseDlg(false);
            F<ListView>("List").MouseDoubleClick += (s, e) => { var x = F<ListView>("List").SelectedItem as Entry; if (x != null) Explorer(x.Path, true); };
            F<ListView>("List").SizeChanged += (s, e) => Columns();

            W.SourceInitialized += (s, e) => { int v = dark ? 1 : 0; var h = new WindowInteropHelper(W).Handle; DwmSetWindowAttribute(h, 20, ref v, 4); int round = 2; DwmSetWindowAttribute(h, 33, ref round, 4); };
            W.Closing += (s, e) =>
            {
                if (Running)
                {
                    if (MessageBox.Show(W, L.T("Files are still being copied. Closing will stop Robocopy.\n\nClose anyway?"), "RoboGUI", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                    userStop = true; run.Stop();
                    if (record != null) { History.End(record, run, run.ListOnly && !dry ? Result.NotStarted : Result.Stopped, run.ListOnly ? L.T("Nothing was changed.") : null); record = null; } // the program may be gone before Finish runs
                }
                SaveLast();
            };
            timer.Tick += (s, e) => Tick();

            Job j = null;
            try { j = Job.Load(jobFile ?? (new[] { LastFile }.Concat(OldLastFiles).FirstOrDefault(File.Exists) ?? LastFile)); } catch { }
            if (jobFile != null && IsRestartFile(jobFile)) try { File.Delete(jobFile); } catch { }
            ToForm(j ?? new Job());
        }

        bool Running { get { return phase == Phase.Scan || phase == Phase.Copy || phase == Phase.List; } }
        void SaveLast() {
#if !TEST
            try { FromForm().Save(LastFile); File.Delete(OldLastFiles[0]); } catch { }
#endif
        }

        // ---------- Form ----------
        static int Int(string s, int def, int max) { int v; return int.TryParse(s.Trim(), out v) && v >= 0 ? Math.Min(v, max) : def; }

        public Job FromForm()
        {
            return new Job
            {
                Source = Box("Source").Text, Target = Box("Target").Text,
                Mode = F<RadioButton>("ModeMirror").IsChecked == true ? CopyMode.Mirror : F<RadioButton>("ModeMove").IsChecked == true ? CopyMode.Move : CopyMode.Copy,
                Subdirs = Chk("Subdirs").IsChecked == true, EmptyDirs = Chk("EmptyDirs").IsChecked == true, SkipOlder = Chk("SkipOlder").IsChecked == true, SkipJunctions = Chk("SkipJunctions").IsChecked == true,
                Files = Box("Files").Text, ExcludeFiles = Box("ExcludeFiles").Text, ExcludeDirs = Box("ExcludeDirs").Text, MaxAgeDays = Int(Box("MaxAgeDays").Text, 0, 36500),
                Threads = (int)(Sel("Threads") ?? 8), Retries = Int(Box("Retries").Text, 3, 1000000), Wait = Int(Box("Wait").Text, 10, 86400),
                CopyFlags = (string)(Sel("CopyFlags") ?? "DAT"), Access = (string)(Sel("Access") ?? ""),
                DirTimes = Chk("DirTimes").IsChecked == true, Unbuffered = Chk("Unbuffered").IsChecked == true, FatTimes = Chk("FatTimes").IsChecked == true, Compress = Chk("Compress").IsChecked == true,
                Extra = Box("Extra").Text, Prescan = Chk("Prescan").IsChecked == true, LogEnabled = Chk("LogEnabled").IsChecked == true, LogAppend = Chk("LogAppend").IsChecked == true, LogFile = Box("LogFile").Text,
                Brake = Chk("Brake").IsChecked == true, BrakePercent = Math.Max(1, Int(Box("BrakePercent").Text, 25, 99))
            };
        }

        public void ToForm(Job j)
        {
            loading = true;
            Box("Source").Text = j.Source; Box("Target").Text = j.Target;
            F<RadioButton>(j.Mode == CopyMode.Mirror ? "ModeMirror" : j.Mode == CopyMode.Move ? "ModeMove" : "ModeCopy").IsChecked = true;
            Chk("Subdirs").IsChecked = j.Subdirs; Chk("EmptyDirs").IsChecked = j.EmptyDirs; Chk("SkipOlder").IsChecked = j.SkipOlder; Chk("SkipJunctions").IsChecked = j.SkipJunctions;
            Box("Files").Text = j.Files; Box("ExcludeFiles").Text = j.ExcludeFiles; Box("ExcludeDirs").Text = j.ExcludeDirs; Box("MaxAgeDays").Text = j.MaxAgeDays.ToString();
            Pick("Threads", j.Threads); Box("Retries").Text = j.Retries.ToString(); Box("Wait").Text = j.Wait.ToString(); Pick("CopyFlags", j.CopyFlags); Pick("Access", j.Access ?? "");
            Chk("DirTimes").IsChecked = j.DirTimes; Chk("Unbuffered").IsChecked = j.Unbuffered; Chk("FatTimes").IsChecked = j.FatTimes; Chk("Compress").IsChecked = j.Compress;
            Box("Extra").Text = j.Extra; Chk("Prescan").IsChecked = j.Prescan; Chk("LogEnabled").IsChecked = j.LogEnabled; Chk("LogAppend").IsChecked = j.LogAppend; Box("LogFile").Text = j.LogFile; Chk("Brake").IsChecked = j.Brake; Box("BrakePercent").Text = j.BrakePercent.ToString();
            loading = false; Changed();
        }

        void Changed()
        {
            if (loading) return;
            var j = FromForm();
            bool mirror = j.Mode == CopyMode.Mirror;
            Chk("Subdirs").IsEnabled = !mirror; Chk("EmptyDirs").IsEnabled = j.Mode == CopyMode.Copy && j.Subdirs;
            Chk("Prescan").IsEnabled = !Cmd.DeletesInTarget(j) && !Cmd.DeletesInSource(j);
            F<DockPanel>("BrakeRow").IsEnabled = Cmd.DeletesInTarget(j); Box("BrakePercent").IsEnabled = j.Brake;
            Box("LogFile").IsEnabled = Chk("LogAppend").IsEnabled = j.LogEnabled;
            Box("CmdText").Text = Cmd.CleanPath(j.Source).Length == 0 || Cmd.CleanPath(j.Target).Length == 0 ? L.T("The finished command appears here once source and target are set.") : Cmd.Display(j);
            Btn("CopyCmd").IsEnabled = Cmd.CleanPath(j.Source).Length > 0 && Cmd.CleanPath(j.Target).Length > 0;
            if (!admin) Txt("AdminText").Text = Cmd.NeedsAdmin(j) ? L.T("Needs administrator rights") : "";
        }

        void ApplyPreset(int v)
        {
            var old = FromForm();
            var j = new Job { Source = old.Source, Target = old.Target, LogEnabled = old.LogEnabled, LogFile = old.LogFile, LogAppend = old.LogAppend, Brake = old.Brake, BrakePercent = old.BrakePercent };
            if (v == 2) { j.CopyFlags = "DATSOU"; j.Threads = 16; }
            if (v == 3) { j.CopyFlags = "DATSOU"; j.Threads = 4; j.FatTimes = true; j.Access = "ZB"; j.ExcludeDirs = "$RECYCLE.BIN; System Volume Information"; }
            if (v == 4) j.Threads = 32;
            if (v == 5) { j.Threads = 1; j.Unbuffered = true; }
            ToForm(j);
        }

        void Browse(string box, string title)
        {
            var p = FolderPicker.Show(new WindowInteropHelper(W).Handle, title, Cmd.CleanPath(Box(box).Text));
            if (p != null) Box(box).Text = p;
        }

        void Drop(string box)
        {
            var b = Box(box);
            b.PreviewDragOver += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
            b.PreviewDrop += (s, e) =>
            {
                var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f == null || f.Length == 0) return;
                b.Text = Directory.Exists(f[0]) ? f[0] : Path.GetDirectoryName(f[0]); e.Handled = true;
            };
        }

        async void Clip(string text, Button b)
        {
            var old = b.Content;
            try { Clipboard.SetDataObject(text, true); b.Content = L.T("Copied"); } catch { b.Content = L.T("Not possible"); }
            b.IsEnabled = false; await Task.Delay(1200); b.Content = old; b.IsEnabled = true;
        }

        static void Explorer(string path, bool select)
        {
            try
            {
                if (select && !File.Exists(path) && !Directory.Exists(path)) { path = Path.GetDirectoryName(path.TrimEnd('\\')); select = false; }
                Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), (select ? "/select," : "") + "\"" + path.TrimEnd('\\') + (path.TrimEnd('\\').EndsWith(":") ? "\\" : "") + "\"");
            }
            catch { }
        }

        const string RestartPrefix = "RoboGUI-restart-";
        static bool IsRestartFile(string f) { f = Path.GetFileName(f); return f.StartsWith(RestartPrefix, StringComparison.Ordinal) && f.EndsWith(".xml", StringComparison.Ordinal); }

        void RestartAsAdmin()
        {
            if (Running) { var _ = Ask(L.T("Not possible right now"), L.T("A job is still running. You can restart as administrator afterwards."), "OK", null); return; }
            var f = Path.Combine(Path.GetTempPath(), RestartPrefix + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                FromForm().Save(f);
                Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "\"" + f + "\" " + L.Override) { UseShellExecute = true, Verb = "runas" });
                W.Close();
            }
            catch (System.ComponentModel.Win32Exception) { try { File.Delete(f); } catch { } } // UAC prompt declined
        }

        // ---------- In-window dialog ----------
        TaskCompletionSource<bool> dlg;
        public bool DialogOpen { get { return dlg != null; } }
        Task<bool> Ask(string title, string text, string ok, string cancel, bool hold = false)
        {
            if (dlg != null) CloseDlg(false);
            Txt("DlgTitle").Text = title; Txt("DlgText").Text = text; Btn("DlgOk").Content = ok; Btn("DlgCancel").Content = cancel ?? ""; Show(Btn("DlgCancel"), cancel != null); Show(Btn("DlgOk"), !hold); Show(Btn("DlgHold"), hold);
            Show(F<Border>("Overlay"), true);
            dlg = new TaskCompletionSource<bool>();
            W.Dispatcher.BeginInvoke(new Action(() => Btn(cancel != null ? "DlgCancel" : "DlgOk").Focus()), DispatcherPriority.Input);
            return dlg.Task;
        }
        public void CloseDlg(bool r) { if (dlg == null) return; var d = dlg; dlg = null; Show(F<Border>("Overlay"), false); d.TrySetResult(r); }

        // ---------- Run flow ----------
        const double HoldSeconds = 1;
        bool busy, dry, braked;
        HistoryEntry record;     // history entry of the current run
        public async Task Begin(bool listOnly)
        {
            if (busy || Running) return;
            busy = true;
            try
            {
                var job = FromForm();
                Btn("Start").IsEnabled = Btn("DryRun").IsEnabled = false;
                var err = await Task.Run(() => Cmd.Validate(job));
                if (err != null) { await Ask(L.T("Cannot start like this"), err, "OK", null); return; }
                SaveLast();
                dry = listOnly; braked = false; record = await Task.Run(() => History.Begin(job, listOnly, null));
                plan = null; userStop = skipScan = false; samples.Clear(); chart.Clear(); etaSmooth = lastChart = 0; shownVersion = -1; Btn("Pause").Content = L.T("Pause"); Btn("Pause").Tag = "\uE769"; ring.Value = 0;
                started = DateTime.Now; clock.Restart();
                F<RadioButton>("TabStatus").IsChecked = true; F<RadioButton>("FCopied").IsChecked = true;
                Native.SetThreadExecutionState(0x80000001); // keep the PC awake
                timer.Start();

                bool delT = Cmd.DeletesInTarget(job), delS = Cmd.DeletesInSource(job);
                if (!listOnly && (job.Prescan || delT || delS))
                {
                    await Exec(new Run(job, true), Phase.Scan, false);
                    if (userStop || run.StartError != null || (!skipScan && run.ExitCode >= 16)) { Finish(); return; }
                    if (!skipScan)
                    {
                        plan = run.P.T;
                        var q = Question(job, plan, delT, delS);
                        if (q != null)
                        {
                            Tick();
                            timer.Stop(); clock.Stop();
                            bool brake = Brake.Hit(job, plan);
                            if (!await Ask(q.Item1, q.Item2, q.Item3, L.T("Do not start"), brake)) { braked = brake; run.Stop(); userStop = true; Finish(); return; }
                            timer.Start();
                        }
                    }
                }
                started = DateTime.Now; clock.Restart();
                await Exec(new Run(job, listOnly), listOnly ? Phase.List : Phase.Copy, true);
                Finish();
            }
            finally { busy = false; Btn("Start").IsEnabled = Btn("DryRun").IsEnabled = true; }
        }

        Tuple<string, string, string> Question(Job job, Totals p, bool delT, bool delS)
        {
            var t = new List<string>(); string title = null, ok = L.T("Start anyway");
            if (delT && p.Extra + p.ExtraDirs > 0)
            {
                title = L.T("Files in the target will be deleted"); ok = L.T("Delete and start");
                t.Add(L.F("These items exist only in the target and will be permanently deleted: {0} ({1}) and {2}.\n\nTarget: {3}", Fmt.N(p.Extra, "file", "files"), Fmt.Bytes(p.ExtraBytes), Fmt.N(p.ExtraDirs, "folder", "folders"), Cmd.CleanPath(job.Target)));
                if (Brake.Hit(job, p)) { title = L.T("Deletion brake: unusually many files would be deleted"); t.Insert(0, Brake.Text(job, p)); }
                if (p.Copied + p.Skipped == 0) t.Add(L.T("Warning: not a single file was found in the source. Check that the source folder is correct."));
            }
            if (delS)
            {
                title = title ?? L.T("Files in the source will be deleted"); ok = delT ? ok : L.T("Move");
                t.Add(L.F(p.Copied == 1 ? "{0} file ({1}) will be copied and then deleted from the source." : "{0} files ({1}) will be copied and then deleted from the source.", Fmt.Num(p.Copied), Fmt.Bytes(p.CopiedBytes)) + (p.Skipped > 0 ? " " + L.T("Skipped files stay there.") : "") + "\n\n" + L.T("Source") + ": " + Cmd.CleanPath(job.Source));
            }
            ulong free, a, b;
            if (GetDiskFreeSpaceEx(Path.GetPathRoot(Cmd.CleanPath(job.Target)).TrimEnd('\\') + "\\", out free, out a, out b) && free < (ulong)p.CopiedBytes)
            {
                title = title ?? L.T("There may not be enough space in the target");
                t.Add(L.F("{0} need to be copied, {1} are free. It may still fit if existing files are replaced.", Fmt.Bytes(p.CopiedBytes), Fmt.Bytes(free)));
            }
            if (title != null && run.P.Errors.Count > 0) t.Add(L.P(run.P.Errors.Count, "There was {0} error while counting, so the numbers may be incomplete.", "There were {0} errors while counting, so the numbers may be incomplete."));
            return title == null ? null : Tuple.Create(title, string.Join("\n\n", t), ok);
        }

        async Task Exec(Run r, Phase p, bool log)
        {
            run = r; phase = p; shownVersion = -1; lastList = 0; Buttons(); Tick();
            await Task.Run(() => r.Execute(log));
        }

        void Finish()
        {
            timer.Stop(); clock.Stop(); ended = DateTime.Now; phase = Phase.Done;
            Native.SetThreadExecutionState(0x80000000);
            if (phase == Phase.Done && dlg != null) CloseDlg(false);
            int level; var text = run.Explain(out level);
            if (userStop && run.ListOnly) { level = 1; text = L.T("Nothing was changed."); }
            if (run.LogError != null) { text += " " + L.F("The log could not be written: {0}", run.LogError); level = Math.Max(level, 1); }
            if (level == 2) { F<RadioButton>(run.P.Errors.Count > 0 ? "FError" : "FRaw").IsChecked = true; }
            var t = run.P.T;
            Show(Txt("StateIcon"), true); Txt("StateIcon").Text = level == 0 ? "\uE73E" : level == 1 ? "\uE7BA" : "\uE711";
            Txt("StateIcon").Foreground = B(level == 0 ? "Good" : level == 1 ? "Warn" : "Bad");
            Txt("State").Text = L.T(userStop ? (run.ListOnly ? "Not started" : "Stopped") : level == 2 ? (run.ExitCode >= 16 || run.StartError != null ? "Failed" : "Finished with errors") : run.ListOnly ? "Dry run finished, nothing changed" : "Finished");
            Txt("StateSub").Text = text;
            var bar = ring; bar.IsIndeterminate = false;
            if (!userStop) bar.Value = run.ExitCode >= 16 || run.ExitCode < 0 ? 0 : 1;
            bar.Foreground = B(level == 0 ? "Good" : level == 1 ? "Warn" : "Bad");
            Txt("Percent").Text = "";
            Txt("Amount").Text = run.ExitCode >= 16 || run.StartError != null ? " " : run.ListOnly ? L.F("To copy: {0}, {1}", Fmt.N(t.Copied, "file", "files"), Fmt.Bytes(t.CopiedBytes)) : L.F("{0} copied in {1}", Fmt.Bytes(t.CopiedBytes), Fmt.Clock(clock.Elapsed));
            Txt("Eta").Text = L.F("Ended at {0}", ended.ToString("HH:mm:ss")) + (run.ExitCode >= 0 && !run.Stopped ? "  ·  " + L.F("exit code {0}", run.ExitCode) : "");
            var avg = run.ListOnly || clock.Elapsed.TotalSeconds < 0.5 ? 0 : t.CopiedBytes / clock.Elapsed.TotalSeconds;
            Txt("Speed").Text = avg > 0 ? Fmt.Bytes(avg) + "/s" : "–"; Txt("SpeedSub").Text = avg > 0 ? L.T("Average") : "";
            Show(F<StackPanel>("FilePanel"), false); Show(F<StackPanel>("DonePanel"), true);
            Show(Btn("OpenLog"), run.Job.LogEnabled && !run.ListOnly && run.LogError == null || run.Job.LogEnabled && run.ListOnly && !userStop && run.LogError == null);
            Show(Btn("CopyReport"), !userStop || !run.ListOnly);
            Tiles(t, run.P.Errors.Values.Count(e => !e.Resolved)); Buttons(); RefreshList(true);
            W.TaskbarItemInfo.ProgressState = level == 2 ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None; if (level == 2) W.TaskbarItemInfo.ProgressValue = 1;
            if (!W.IsActive) Flash();
            if (record != null) { var r = record; record = null; History.End(r, run, braked ? Result.Brake : userStop && run.ListOnly && !dry ? Result.NotStarted : (Result?)null, (braked ? Brake.Text(run.Job, t) + " " : "") + text); }
        }

        string page = "SetupPage";
        void Page(string name)
        {
            page = name; bool setup = name == "SetupPage";
            foreach (var n in new[] { "SetupPage", "StatusPage", "HistoryPage", "SchedulePage" }) Show(F<UIElement>(n), n == name);
            Show(F<DockPanel>("CmdRow"), setup); Show(F<StackPanel>("PresetRow"), setup);
            if (name == "StatusPage") RefreshList(true);
            Buttons(); OpenPage();
            F<UIElement>(name).BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }

        void Buttons()
        {
            bool r = Running, job = page == "SetupPage" || page == "StatusPage";
            Show(Btn("Start"), !r && job); Show(Btn("DryRun"), !r && job); Btn("HistLoad").IsEnabled = Btn("SchedLoad").IsEnabled = !r; Show(Btn("Stop"), r); Show(Btn("Pause"), phase == Phase.Copy);
            Show(Btn("Skip"), phase == Phase.Scan && !Cmd.DeletesInTarget(run.Job) && !Cmd.DeletesInSource(run.Job));
            F<ScrollViewer>("SetupPage").IsEnabled = !r; F<StackPanel>("PresetRow").IsEnabled = !r;
        }

        static double Work(long bytes, long copied, long skipped) { return bytes + 262144.0 * copied + 4096.0 * skipped; }

        void Tick()
        {
            if (run == null || !Running) return;
            Totals t; string cur, dir; long size; double pct; bool waiting; int errors;
            lock (run.Lock) { var p = run.P; t = p.T.Clone(); cur = p.CurPath; size = p.CurSize; pct = p.CurPct; dir = p.CurDir; waiting = p.WaitingForRetry; errors = p.Errors.Values.Count(e => !e.Resolved); }
            bool mt = Cmd.IsMultiThreaded(run.Job);
            double now = clock.Elapsed.TotalSeconds;
            Show(F<StackPanel>("DonePanel"), false);
            Tiles(t, errors);
            if (now - lastList > 0.6) { lastList = now; RefreshList(false); }
            Show(Txt("StateIcon"), false);
            var bar = ring; bar.Foreground = B("Accent");

            if (phase != Phase.Copy)
            {
                Txt("State").Text = phase == Phase.Scan ? L.T("Counting files") : L.T("Dry run, nothing is changed");
                Txt("StateSub").Text = Route(); Txt("Percent").Text = ""; bar.IsIndeterminate = true;
                Txt("Amount").Text = L.F("{0} checked, {1} to copy", Fmt.N(t.Copied + t.Skipped, "file", "files"), Fmt.Bytes(t.CopiedBytes)); Txt("Eta").Text = L.F("Running for {0}", Fmt.Clock(clock.Elapsed));
                Show(F<StackPanel>("FilePanel"), true); Txt("FileName").Text = dir; Txt("FilePct").Text = ""; Show(F<ProgressBar>("FileBar"), false);
                Txt("Speed").Text = "–"; Txt("SpeedSub").Text = ""; W.TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Indeterminate;
                return;
            }

            long done = t.CopiedBytes + (cur != null ? (long)(size * pct / 100) : 0);
            if (mt)
            {
                // When copying several files at once, Robocopy reports no per-file progress, so we use the bytes written by the process.
                long io = run.BytesWritten(); if (plan != null) io = Math.Min(io, plan.CopiedBytes);
                done = Math.Max(done, io);
            }
            double work = Work(done, t.Copied, t.Skipped);
            if (!run.Paused) samples.Enqueue(Tuple.Create(now, (double)done, work));
            while (samples.Count > 2 && now - samples.Peek().Item1 > 20) samples.Dequeue();
            double speed = 0;
            if (samples.Count > 1 && !run.Paused) { var a = samples.Last(); var b = samples.First(x => a.Item1 - x.Item1 <= 3); if (a.Item1 > b.Item1) speed = Math.Max(0, (a.Item2 - b.Item2) / (a.Item1 - b.Item1)); }
            if (now - lastChart >= 0.5 && !run.Paused) { lastChart = now; chart.Add(now, speed); }

            Txt("State").Text = L.T(run.Paused ? "Paused" : waiting ? "Waiting before trying again" : run.Job.Mode == CopyMode.Move ? "Moving" : run.Job.Mode == CopyMode.Mirror ? "Mirroring" : "Copying");
            Txt("StateSub").Text = Route();
            Txt("Speed").Text = Fmt.Bytes(speed) + "/s"; Txt("SpeedSub").Text = now > 1 ? L.F("avg. {0}/s", Fmt.Bytes(done / now)) : "";
            string eta = "";
            if (plan != null)
            {
                double all = Work(plan.CopiedBytes, plan.Copied, plan.Skipped), f = all > 0 ? Math.Min(0.999, work / all) : 0;
                bar.IsIndeterminate = false; bar.Value = f; Txt("Percent").Text = L.F("{0}%", Math.Floor(f * 100));
                Txt("Amount").Text = L.F("{0} of {1}", Fmt.Bytes(done), Fmt.Bytes(plan.CopiedBytes)) + "  ·  " + L.F("{0} of {1}", Fmt.Num(t.Copied), Fmt.N(plan.Copied, "file", "files")) + (plan.Skipped > 0 ? "  ·  " + L.F("{0} of {1} checked", Fmt.Num(t.Copied + t.Skipped), Fmt.Num(plan.Copied + plan.Skipped)) : "");
                if (samples.Count > 5 && now > 3)
                {
                    var a = samples.Last(); var b = samples.Peek(); double rate = (a.Item3 - b.Item3) / (a.Item1 - b.Item1);
                    if (rate > 0) { double e = (all - work) / rate; etaSmooth = etaSmooth <= 0 ? e : etaSmooth * 0.85 + e * 0.15; eta = "  ·  " + L.F("{0} left", Fmt.Rough(etaSmooth)); }
                }
                W.TaskbarItemInfo.ProgressState = run.Paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal; W.TaskbarItemInfo.ProgressValue = f;
            }
            else { bar.IsIndeterminate = !run.Paused; Txt("Percent").Text = ""; Txt("Amount").Text = L.F("{0} copied", Fmt.Bytes(done)) + "  ·  " + Fmt.N(t.Copied, "file", "files"); W.TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Indeterminate; }
            Txt("Eta").Text = L.F("Running for {0}", Fmt.Clock(clock.Elapsed)) + eta;
            Show(F<StackPanel>("FilePanel"), true); Show(F<ProgressBar>("FileBar"), !mt);
            Txt("FileName").Text = cur != null ? (mt ? L.F("{0} in parallel, latest:", run.Job.Threads) + " " : "") + run.P.Short(cur) : dir;
            Txt("FilePct").Text = cur == null ? "" : mt ? Fmt.Bytes(size) : L.F("{0}% of {1}", Math.Floor(pct), Fmt.Bytes(size)); F<ProgressBar>("FileBar").Value = cur != null ? pct / 100 : 0;
        }

        string Route() { return Cmd.CleanPath(run.Job.Source) + "  →  " + Cmd.CleanPath(run.Job.Target); }

        void Tiles(Totals t, int errors)
        {
            bool del = Cmd.DeletesInTarget(run.Job), plan = run.ListOnly;
            Txt("LCopied").Text = L.T(plan ? "To copy" : "Copied"); Txt("VCopied").Text = Fmt.Num(t.Copied); Txt("SCopied").Text = Fmt.Bytes(t.CopiedBytes) + (t.NewDirs > 0 ? ", " + Fmt.N(t.NewDirs, "new folder", "new folders") : "");
            Txt("VSkipped").Text = Fmt.Num(t.Skipped); Txt("SSkipped").Text = t.Skipped > 0 ? Fmt.Bytes(t.SkippedBytes) + "" : " ";
            var name = L.T(del ? (plan ? "To delete" : "Deleted") : "Only in target");
            Txt("LExtra").Text = name; F<RadioButton>("FExtra").Content = name; Txt("VExtra").Text = Fmt.Num(t.Extra); Txt("SExtra").Text = t.Extra + t.ExtraDirs > 0 ? Fmt.Bytes(t.ExtraBytes) + ", " + Fmt.N(t.ExtraDirs, "folder", "folders") : " ";
            long e = Math.Max(errors, t.Failed);
            Txt("VError").Text = Fmt.Num(e); F<Border>("ErrBox").BorderBrush = B(e > 0 ? "Bad" : "Line"); Txt("SError").Text = e > 0 ? L.T("Details under “Errors”") : " ";
            F<RadioButton>("FError").Content = L.T("Errors") + (e > 0 ? " (" + Fmt.Num(e) + ")" : "");
        }

        // ---------- List ----------
        void Filter(string n, Kind k) { F<RadioButton>(n).Checked += (s, e) => { raw = false; filter = k; RefreshList(true); }; }

        static ScrollViewer Scroller(DependencyObject d)
        {
            if (d is ScrollViewer) return (ScrollViewer)d;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) { var r = Scroller(VisualTreeHelper.GetChild(d, i)); if (r != null) return r; }
            return null;
        }

        void RefreshList(bool force)
        {
            var list = F<ListView>("List"); var box = Box("RawBox");
            Show(list, !raw); Show(box, raw);
            if (run == null || F<Grid>("StatusPage").Visibility != Visibility.Visible) return;
            if (raw)
            {
                string s; lock (run.Lock) { if (!force && run.Version == shownVersion) return; shownVersion = run.Version; s = string.Join("\r\n", run.Raw.Skip(Math.Max(0, run.Raw.Count - 1500))); }
                // only follow the output if already scrolled to the end
                var v = Scroller(box); bool end = force || v == null || v.VerticalOffset >= v.ScrollableHeight - 5;
                if (end) { box.Text = s; box.ScrollToEnd(); }
                Show(Txt("Empty"), false); Txt("ListHint").Text = ""; return;
            }
            // Newest rows are on top. If the user has scrolled down, leave their position alone.
            var sv = Scroller(list);
            if (!force && sv != null && sv.VerticalOffset > 0) { Txt("ListHint").Text = L.T("List is on hold, scroll up for new entries"); return; }
            Entry[] a;
            lock (run.Lock) { if (!force && run.Version == shownVersion && filter != Kind.Error) return; shownVersion = run.Version; a = run.Items[filter].Reverse().ToArray(); }
            if (filter == Kind.Error) foreach (var x in a) { var h = Fmt.Hint(x.Code); if (h.Length > 0 && x.Reason != null && x.Reason.Length > 0 && !x.Reason.Contains(h)) x.Reason += " " + h; }
            list.ItemsSource = a;
            Show(Txt("Empty"), a.Length == 0); Txt("Empty").Text = filter == Kind.Folder && Cmd.IsMultiThreaded(run.Job) ? L.T("Robocopy only reports new folders when copying one file at a time.") : L.T("Nothing here yet."); Txt("ListHint").Text = a.Length >= 5000 ? L.T("The latest 5,000 entries") : "";
        }

        void Columns()
        {
            var l = F<ListView>("List"); var g = ((GridView)l.View).Columns; double w = l.ActualWidth - 72 - 190 - 84 - 28;
            if (w > 200) { g[2].Width = Math.Floor(w * 0.55); g[4].Width = Math.Floor(w * 0.45); }
        }

        string Report()
        {
            var t = run.P.T; var s = new StringBuilder(); int l; var text = run.Explain(out l);
            s.AppendLine("- " + L.T(run.ListOnly ? "Dry run with Robocopy" : run.Job.Mode == CopyMode.Move ? "Moved data with Robocopy" : run.Job.Mode == CopyMode.Mirror ? "Mirrored folder with Robocopy" : "Copied data with Robocopy"));
            s.AppendLine("- " + L.T("Source") + ": " + Cmd.CleanPath(run.Job.Source)); s.AppendLine("- " + L.T("Target") + ": " + Cmd.CleanPath(run.Job.Target));
            s.AppendLine("- " + L.F("Time: {0:yyyy-MM-dd HH:mm} to {1:HH:mm}, duration {2}", started, ended, Fmt.Clock(clock.Elapsed)));
            s.AppendLine("- " + L.T(run.ListOnly ? "To copy" : "Copied") + ": " + Fmt.N(t.Copied, "file", "files") + ", " + Fmt.Bytes(t.CopiedBytes) + "; " + L.F("skipped: {0}", Fmt.Num(t.Skipped)));
            if (Cmd.DeletesInTarget(run.Job)) s.AppendLine("- " + L.T(run.ListOnly ? "To delete in target" : "Deleted in target") + ": " + Fmt.N(t.Extra, "file", "files") + ", " + Fmt.N(t.ExtraDirs, "folder", "folders"));
            s.AppendLine("- " + L.T("Errors") + ": " + Fmt.Num(Math.Max(t.Failed, run.P.Errors.Values.Count(e => !e.Resolved)))); s.Append("- " + L.T("Result") + ": " + text);
            return s.ToString();
        }

        // ---------- Appearance ----------
        bool dark;
        void ApplyTheme()
        {
            try { dark = (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) == 0; } catch { }
#if TEST
            if (TestHook.Light) dark = false;
#endif
            Action<string, string, string> c = (n, l, d) => { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? d : l)); b.Freeze(); W.Resources[n] = b; };
            c("Page", "#f2f4f7", "#0f1115"); c("Surface", "#ffffff", "#181b21"); c("Raised", "#e6eaf0", "#232831"); c("Seg", "#ffffff", "#39414e"); c("Field", "#f6f8fa", "#12151a"); c("Line", "#dfe4ea", "#272c35"); c("Grid", "#e9edf2", "#232831");
            c("Ink", "#16191d", "#eef1f5"); c("Muted", "#5c6570", "#98a1ae"); c("Pick", "#e4eefb", "#1b2a3e"); c("Thumb", "#b4bcc7", "#4a5361"); c("TrackBg", "#dce7f5", "#232b37");
            c("Accent", "#257de0", "#3d94f2"); c("AccentFill", "#2370cd", "#2370cd"); c("Good", "#0a9a20", "#2bbf43"); c("Warn", "#c98300", "#fbb315"); c("Bad", "#dc3c3d", "#f05a5b");
        }

        [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool GetDiskFreeSpaceEx(string d, out ulong free, out ulong total, out ulong tfree);
        [StructLayout(LayoutKind.Sequential)] struct FLASHWINFO { public uint Size; public IntPtr Hwnd; public uint Flags, Count, Timeout; }
        [DllImport("user32")] static extern bool FlashWindowEx(ref FLASHWINFO f);
        void Flash() { var f = new FLASHWINFO { Hwnd = new WindowInteropHelper(W).Handle, Flags = 2, Count = 4 }; f.Size = (uint)Marshal.SizeOf(f); FlashWindowEx(ref f); }
    }

    /// <summary>Progress ring. Values are animated; while progress is unknown, an arc spins.</summary>
    class Ring : FrameworkElement
    {
        static DependencyProperty Reg(string n, Type t, object def) { return DependencyProperty.Register(n, t, typeof(Ring), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender)); }
        public static readonly DependencyProperty TrackProperty = Reg("Track", typeof(Brush), Brushes.Gray);
        static readonly DependencyProperty ForegroundProperty = Reg("Foreground", typeof(Brush), Brushes.Blue);
        static readonly DependencyProperty ShownProperty = Reg("Shown", typeof(double), 0.0);
        static readonly DependencyProperty SpinProperty = Reg("Spin", typeof(double), 0.0);
        double target; bool indeterminate;
        public Brush Foreground { get { return (Brush)GetValue(ForegroundProperty); } set { SetValue(ForegroundProperty, value); } }
        public double Value { get { return target; } set { if (target == value) return; target = value; BeginAnimation(ShownProperty, new DoubleAnimation(value, TimeSpan.FromMilliseconds(250))); } }
        public bool IsIndeterminate
        {
            get { return indeterminate; }
            set { if (indeterminate == value) return; indeterminate = value; BeginAnimation(SpinProperty, value ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever } : null); InvalidateVisual(); }
        }
        protected override void OnRender(DrawingContext d)
        {
            const double t = 12; double r = Math.Min(ActualWidth, ActualHeight) / 2 - t / 2; if (r <= 0) return;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            d.DrawEllipse(null, new Pen((Brush)GetValue(TrackProperty), t), c, r, r);
            double start = indeterminate ? (double)GetValue(SpinProperty) : 0, sweep = indeterminate ? 80 : 360 * (double)GetValue(ShownProperty);
            if (sweep <= 0.5) return;
            var pen = new Pen(Foreground, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (sweep >= 359.9) { d.DrawEllipse(null, pen, c, r, r); return; }
            Func<double, Point> at = a => new Point(c.X + r * Math.Sin(a * Math.PI / 180), c.Y - r * Math.Cos(a * Math.PI / 180));
            var g = new StreamGeometry(); using (var x = g.Open()) { x.BeginFigure(at(start), false, false); x.ArcTo(at(start + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false); }
            d.DrawGeometry(null, pen, g);
        }
    }

    /// <summary>Speed over time as a single line, with values on hover.</summary>
    class SpeedChart : FrameworkElement
    {
        public Ui Ui;
        List<Point> pts = new List<Point>();
        double? hover;
        public void Clear() { pts.Clear(); InvalidateVisual(); }
        public void Add(double t, double v)
        {
            pts.Add(new Point(t, v));
            if (pts.Count > 600) { var n = new List<Point>(); for (int i = 0; i + 1 < pts.Count; i += 2) n.Add(new Point(pts[i + 1].X, (pts[i].Y + pts[i + 1].Y) / 2)); pts = n; }
            InvalidateVisual();
        }
        protected override void OnMouseMove(MouseEventArgs e) { hover = e.GetPosition(this).X; InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { hover = null; InvalidateVisual(); }
        Brush B(string n) { return (Brush)Ui.W.Resources[n]; }
        FormattedText T(string s, string brush) { return new FormattedText(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, B(brush), VisualTreeHelper.GetDpi(this).PixelsPerDip); }
        protected override void OnRender(DrawingContext d)
        {
            double w = ActualWidth, h = ActualHeight; if (w < 20 || h < 20) return;
            d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            var grid = new Pen(B("Line"), 1); d.DrawLine(grid, new Point(0, h - .5), new Point(w, h - .5));
            if (pts.Count < 2) { d.DrawText(T(L.T("No history yet"), "Muted"), new Point(0, 0)); return; }
            double max = Math.Max(1, pts.Max(p => p.Y)), x0 = pts[0].X, dx = Math.Max(0.1, pts[pts.Count - 1].X - x0), top = 16;
            Func<Point, Point> m = p => new Point((p.X - x0) / dx * w, h - 1 - p.Y / max * (h - 1 - top));
            d.DrawLine(new Pen(B("Grid"), 1), new Point(0, top + .5), new Point(w, top + .5)); d.DrawText(T("max. " + Fmt.Bytes(max) + "/s", "Muted"), new Point(0, 0));
            var line = new StreamGeometry(); using (var g = line.Open()) { g.BeginFigure(m(pts[0]), false, false); g.PolyLineTo(pts.Skip(1).Select(m).ToList(), true, true); }
            var area = new StreamGeometry(); using (var g = area.Open()) { g.BeginFigure(new Point(0, h - 1), true, true); g.PolyLineTo(pts.Select(m).ToList(), false, false); g.LineTo(new Point(w, h - 1), false, false); }
            d.PushOpacity(0.12); d.DrawGeometry(B("Accent"), null, area); d.Pop();
            d.DrawGeometry(null, new Pen(B("Accent"), 2) { LineJoin = PenLineJoin.Round }, line);
            if (hover.HasValue)
            {
                var p = pts.OrderBy(q => Math.Abs(m(q).X - hover.Value)).First(); var c = m(p);
                d.DrawLine(new Pen(B("Muted"), 1), new Point(c.X, top), new Point(c.X, h)); d.DrawEllipse(B("Accent"), new Pen(B("Surface"), 2), c, 5, 5);
                var t = T(Fmt.Clock(TimeSpan.FromSeconds(p.X)) + "   " + Fmt.Bytes(p.Y) + "/s", "Ink"); double x = Math.Max(0, Math.Min(w - t.Width - 12, c.X - t.Width / 2 - 6));
                d.DrawRoundedRectangle(B("Surface"), new Pen(B("Line"), 1), new Rect(x, 0, t.Width + 12, t.Height + 6), 4, 4); d.DrawText(t, new Point(x + 6, 3));
            }
        }
    }

    /// <summary>The standard Windows folder picker (.NET Framework does not expose it).</summary>
    static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class Dialog { }
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner); void SetFileTypes(uint c, IntPtr f); void SetFileTypeIndex(uint i); void GetFileTypeIndex(out uint i); void Advise(IntPtr e, out uint c); void Unadvise(uint c);
            void SetOptions(uint o); void GetOptions(out uint o); void SetDefaultFolder(IShellItem i); void SetFolder(IShellItem i); void GetFolder(out IShellItem i); void GetCurrentSelection(out IShellItem i);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string n); void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string n); void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string t);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string t); void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string t); void GetResult(out IShellItem i);
        }
        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem { void BindToHandler(IntPtr a, ref Guid b, ref Guid c, out IntPtr d); void GetParent(out IShellItem i); void GetDisplayName(uint n, [MarshalAs(UnmanagedType.LPWStr)] out string s); }
        [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string p, IntPtr c, ref Guid id, out IShellItem i);

        public static string Show(IntPtr owner, string title, string start)
        {
            var d = (IFileDialog)new Dialog(); uint o; d.GetOptions(out o); d.SetOptions(o | 0x20 | 0x40); d.SetTitle(title);
            try { if (start.Length > 0 && Directory.Exists(start)) { var g = typeof(IShellItem).GUID; IShellItem i; SHCreateItemFromParsingName(start, IntPtr.Zero, ref g, out i); d.SetFolder(i); } } catch { }
            if (d.Show(owner) != 0) return null;
            IShellItem r; d.GetResult(out r); string s; r.GetDisplayName(0x80058000, out s); return s;
        }
    }

    /// <summary>The button only reacts when mouse button, Space or Enter is held until it is filled. Letting go earlier does nothing.</summary>
    public class HoldToConfirm
    {
        readonly Button b; readonly double seconds;
        readonly GradientStop a = new GradientStop(Color.FromArgb(105, 0, 0, 0), 0), z = new GradientStop(Colors.Transparent, 0);
        bool holding; int attempt; Key key = Key.None, swallow = Key.None;

        public HoldToConfirm(Window w, Button button, double holdSeconds)
        {
            b = button; seconds = holdSeconds;
            Stylus.SetIsPressAndHoldEnabled(b, false); // touch: hold instead of right-click
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) }; brush.GradientStops.Add(a); brush.GradientStops.Add(z);
            b.Loaded += (s, e) => { b.ApplyTemplate(); ((Border)b.Template.FindName("fill", b)).Background = brush; };

            b.PreviewMouseLeftButtonDown += (s, e) => { e.Handled = true; if (holding) return; b.Focus(); if (b.CaptureMouse()) Begin(Key.None); };
            b.PreviewMouseLeftButtonUp += (s, e) => { e.Handled = true; if (key == Key.None) Cancel(); };
            b.PreviewMouseMove += (s, e) => { if (holding && key == Key.None && !new Rect(b.RenderSize).Contains(e.GetPosition(b))) Cancel(); };
            b.LostMouseCapture += (s, e) => { if (key == Key.None) Cancel(); };
            b.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && holding) { e.Handled = true; Cancel(); }
                if (e.Key != Key.Space && e.Key != Key.Enter) return;
                e.Handled = true; if (!e.IsRepeat && !holding) Begin(e.Key);
            };
            b.PreviewKeyUp += (s, e) => { if (e.Key != Key.Space && e.Key != Key.Enter) return; e.Handled = true; if (e.Key == key) Cancel(); };
            b.LostKeyboardFocus += (s, e) => Cancel();
            b.IsEnabledChanged += (s, e) => { if (!b.IsEnabled) Cancel(); };

            // The key is still down when the job starts. Its repeats must not press a button in the dialog that follows.
            w.PreviewKeyDown += (s, e) => { if (swallow == Key.None || e.Key != swallow) return; if (e.IsRepeat) e.Handled = true; else swallow = Key.None; };
            w.PreviewKeyUp += (s, e) => { if (swallow != Key.None && e.Key == swallow) { swallow = Key.None; e.Handled = true; } };
        }

        void Begin(Key k)
        {
            holding = true; key = k; int n = ++attempt;
            var t = Fill(1, seconds); t.Completed += (s, e) => { if (holding && n == attempt) Confirm(); };
            a.BeginAnimation(GradientStop.OffsetProperty, t); z.BeginAnimation(GradientStop.OffsetProperty, Fill(1, seconds));
        }

        void Confirm()
        {
            bool down = key == Key.None ? Mouse.LeftButton == MouseButtonState.Pressed : Keyboard.IsKeyDown(key);
            if (down) swallow = key;
            Cancel();
            if (down) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
        }

        void Cancel()
        {
            if (!holding) return;
            holding = false; key = Key.None; attempt++;
            a.BeginAnimation(GradientStop.OffsetProperty, Fill(0, 0.2)); z.BeginAnimation(GradientStop.OffsetProperty, Fill(0, 0.2));
            if (b.IsMouseCaptured) b.ReleaseMouseCapture();
        }

        static DoubleAnimation Fill(double to, double sec) { return new DoubleAnimation(to, TimeSpan.FromSeconds(sec)); }
    }
}
