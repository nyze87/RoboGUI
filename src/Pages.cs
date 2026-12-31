using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RoboGui
{
    /// <summary>The pages “History” and “Schedule”.</summary>
    public partial class Ui
    {
        readonly DispatcherTimer watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; // scheduled runs happen in another process
        List<HistoryEntry> history = new List<HistoryEntry>();
        bool refreshing;

        void InitPages()
        {
            var hist = F<ListView>("HistList"); var sched = F<ListView>("SchedList");
            hist.SelectionChanged += (s, e) => ShowHistory(); sched.SelectionChanged += (s, e) => ScheduleButtons();
            hist.SizeChanged += (s, e) => Stretch(hist, 3, 180); sched.SizeChanged += (s, e) => Stretch(sched, 2, 180);
            watch.Tick += async (s, e) => await RefreshPages();
            Btn("HistLoad").Click += (s, e) => { var h = hist.SelectedItem as HistoryEntry; if (h != null) LoadSettings(h.Job); };
            Btn("HistLog").Click += (s, e) => { var h = hist.SelectedItem as HistoryEntry; if (h != null) OpenLogFile(h.Job.LogFile); };
            Btn("HistClear").Click += async (s, e) =>
            {
                if (!await Ask(L.T("Clear the history?"), L.T("All entries are removed. Your files, log files and schedules are not touched."), L.T("Clear history"), L.T("Cancel"))) return;
                await Task.Run(() => History.Clear()); await RefreshPages();
            };
            Btn("SchedCreate").Click += async (s, e) => await CreateSchedule();
            Btn("SchedLoad").Click += (s, e) =>
            {
                var x = sched.SelectedItem as Schedule; if (x == null) return;
                Box("SchedName").Text = x.Name; Box("SchedTime").Text = x.Time; for (int i = 0; i < 7; i++) Chk("Day" + i).IsChecked = (x.Days >> i & 1) == 1;
                LoadSettings(x.Job);
            };
            Btn("SchedRun").Click += async (s, e) =>
            {
                var x = sched.SelectedItem as Schedule; if (x == null) return;
                if (await Ask(L.F("Run “{0}” now?", x.Name), L.T("The job runs in the background, exactly as scheduled. The result appears under “History”."), L.T("Run now"), L.T("Cancel"))) await Change(() => Scheduler.RunNow(x));
            };
            Btn("SchedPause").Click += async (s, e) => { var x = sched.SelectedItem as Schedule; if (x != null) await Change(() => Scheduler.SetEnabled(x, x.Missing || !x.Enabled)); };
            Btn("SchedDelete").Click += async (s, e) =>
            {
                var x = sched.SelectedItem as Schedule; if (x == null) return;
                if (await Ask(L.F("Delete the schedule “{0}”?", x.Name), L.T("The job no longer runs automatically. Files and history stay."), L.T("Delete"), L.T("Cancel"))) await Change(() => Scheduler.Delete(x));
            };
            ScheduleButtons();
            W.Loaded += async (s, e) => await Startup();
        }

        /// <summary>A scheduled run has no window, so problems are shown the next time the program is opened.</summary>
        async Task Startup()
        {
            await RefreshPages(); watch.Start();
            await Task.Run(() => { try { Scheduler.All(history); } catch { } }); // repairs tasks if the program file was moved
            var bad = History.Unseen(history); if (bad.Count == 0 || Running || dlg != null) return;
            var h = bad[0];
            if (await Ask(L.T("A scheduled job needs your attention"), h.Schedule + ", " + h.When + ": " + h.ResultText + "\n\n" + h.Detail + (bad.Count > 1 ? "\n\n" + L.F("{0} scheduled runs had problems.", bad.Count) : ""), L.T("Show history"), L.T("Later")))
                F<RadioButton>("TabHistory").IsChecked = true;
        }

        async void OpenPage()
        {
            if (page == "SchedulePage")
            {
                var j = FromForm(); bool ok = Cmd.CleanPath(j.Source).Length > 0 && Cmd.CleanPath(j.Target).Length > 0;
                Txt("SchedJob").Text = ok ? new Schedule { Job = j }.Route + (Cmd.DeletesInTarget(j) ? "  ·  " + (j.Brake ? L.F("deletion brake at {0}%", j.BrakePercent) : L.T("deletion brake off")) : "") : L.T("Choose source and target under “Setup” first.");
                Btn("SchedCreate").IsEnabled = ok;
            }
            if (page == "HistoryPage" || page == "SchedulePage") await RefreshPages();
        }

        async Task RefreshPages()
        {
            if (refreshing) return;
            refreshing = true;
            try
            {
                bool sched = page == "SchedulePage"; string err = null; List<Schedule> all = null;
                var h = await Task.Run(() =>
                {
                    var x = History.Load();
                    if (sched) try { all = Scheduler.All(x); } catch (Exception ex) { err = ex.Message; }
                    return x;
                });
                if (page == "HistoryPage") History.MarkSeen(h);
                int n = History.Unseen(h).Count; F<RadioButton>("TabHistory").Content = L.T("History") + (n > 0 ? " (" + n + ")" : "");
                // An entry is a new object only if its file changed, so the list stays still otherwise.
                var list = F<ListView>("HistList");
                if (list.ItemsSource == null || !h.SequenceEqual(history) || h.Any(x => x.Result == Result.Running)) { history = h; var id = (list.SelectedItem as HistoryEntry)?.File; list.ItemsSource = h.ToArray(); list.SelectedItem = h.FirstOrDefault(x => x.File == id); }
                Show(Txt("HistEmpty"), h.Count == 0); Btn("HistClear").IsEnabled = h.Count > 0;
                if (!sched) return;
                var sl = F<ListView>("SchedList"); var sid = (sl.SelectedItem as Schedule)?.Id;
                all = all ?? new List<Schedule>(); sl.ItemsSource = all; sl.SelectedItem = all.FirstOrDefault(x => x.Id == sid);
                Show(Txt("SchedEmpty"), all.Count == 0); Txt("SchedEmpty").Text = err == null ? L.T("No scheduled jobs yet.") : L.F("The Windows Task Scheduler cannot be reached: {0}", err);
                ScheduleButtons();
            }
            finally { refreshing = false; }
        }

        void ShowHistory()
        {
            var h = F<ListView>("HistList").SelectedItem as HistoryEntry; Show(F<Border>("HistDetail"), h != null); if (h == null) return;
            Txt("HistTitle").Text = h.ResultText + "  ·  " + h.Route;
            var t = h.Totals; bool counted = h.Result != Result.Running && (t.Copied + t.Skipped + t.Extra > 0);
            Txt("HistText").Text = (h.Interrupted ? L.T("RoboGUI ended before the run was finished, for example because the PC was shut down. A new run continues from there.") : h.Detail)
                + (counted ? "\n" + L.T(h.Planned ? "To copy" : "Copied") + ": " + Fmt.N(t.Copied, "file", "files") + ", " + Fmt.Bytes(t.CopiedBytes) + "  ·  " + L.F("skipped: {0}", Fmt.Num(t.Skipped))
                    + (Cmd.DeletesInTarget(h.Job) ? "  ·  " + L.T(h.Planned ? "To delete" : "Deleted") + ": " + Fmt.N(t.Extra, "file", "files") + ", " + Fmt.Bytes(t.ExtraBytes) : "") : "");
            Txt("HistErrors").Text = string.Join("\n", h.Errors.Select(e => e.Path + "  –  " + L.F("Error {0}", e.Code) + ": " + e.Reason)); Show(Txt("HistErrors"), h.Errors.Count > 0);
            Show(Btn("HistLog"), h.Job.LogEnabled && !h.Planned && Cmd.IsLogFile(h.Job.LogFile));
        }

        void ScheduleButtons()
        {
            var x = F<ListView>("SchedList").SelectedItem as Schedule; Show(F<StackPanel>("SchedButtons"), x != null); if (x == null) return;
            bool on = x.Enabled && !x.Missing; Btn("SchedPause").Content = L.T(on ? "Pause" : "Resume"); Btn("SchedPause").Tag = on ? "\uE769" : "\uE768";
        }

        async void OpenLogFile(string file)
        {
            if (!Cmd.IsLogFile(file)) return;
            string err = null; try { Process.Start(new ProcessStartInfo(Cmd.CleanPath(file)) { UseShellExecute = true }); } catch (Exception ex) { err = ex.Message; }
            if (err != null) await Ask(L.T("Cannot open the log"), err, "OK", null);
        }

        void LoadSettings(Job j) { if (Running) return; ToForm(j); F<RadioButton>("TabSetup").IsChecked = true; }

        async Task Change(Action a)
        {
            string err = null; try { await Task.Run(a); } catch (Exception ex) { err = ex.Message; }
            await RefreshPages();
            if (err != null) await Ask(L.T("Windows did not accept the change"), err, "OK", null);
        }

        async Task CreateSchedule()
        {
            var job = FromForm(); var name = Box("SchedName").Text.Trim(); var time = Scheduler.CleanTime(Box("SchedTime").Text);
            int days = Enumerable.Range(0, 7).Where(i => Chk("Day" + i).IsChecked == true).Sum(i => 1 << i);
            var button = Btn("SchedCreate"); button.IsEnabled = false;
            try
            {
                string err = name.Length == 0 ? L.T("Please enter a name for the schedule.") : time == null ? L.T("Please enter a time such as 20:00.") : days == 0 ? L.T("Please choose at least one day.")
                    : Cmd.NeedsAdmin(job) ? L.T("This job needs administrator rights. Scheduled jobs run without them, so choose other permissions and the access mode “Normal”, or start the job by hand.")
                    : await Task.Run(() => Cmd.Validate(job));
                if (err != null) { await Ask(L.T("Cannot schedule like this"), err, "OK", null); return; }
                List<Schedule> all = null; try { all = await Task.Run(() => Scheduler.All(history)); } catch (Exception ex) { err = ex.Message; }
                if (err != null) { await Ask(L.T("Windows did not accept the change"), err, "OK", null); return; }
                var old = all.FirstOrDefault(x => x.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
                if (old != null) name = old.Name; // the name is part of the task name in Windows
                var q = new List<string>();
                if (old != null) q.Add(L.T("A schedule with this name already exists and will be replaced."));
                if (Cmd.DeletesInTarget(job)) q.Add(L.T("Every run deletes files that exist only in the target, without asking.") + " " + (job.Brake ? L.F("The deletion brake stops the run if more than {0}% of the files in the target would be deleted.", job.BrakePercent) : L.T("The deletion brake is off, so there is no limit.")));
                if (Cmd.DeletesInSource(job)) q.Add(L.T("Every run deletes the copied files from the source, without asking."));
                if (q.Count > 0 && !await Ask(L.F("Create the schedule “{0}”?", name), string.Join("\n\n", q) + "\n\n" + new Schedule { Job = job }.Route, L.T("Create schedule"), L.T("Cancel"))) return;
                var s = new Schedule { Id = old == null ? "" : old.Id, Name = name, Time = time, Days = days, Job = job };
                await Change(() => Scheduler.Save(s));
                F<ListView>("SchedList").SelectedItem = (F<ListView>("SchedList").ItemsSource as List<Schedule>)?.FirstOrDefault(x => x.Id == s.Id);
            }
            finally { button.IsEnabled = true; }
        }

        /// <summary>One column takes the space the others leave.</summary>
        static void Stretch(ListView l, int column, double min)
        {
            var g = ((GridView)l.View).Columns; double rest = l.ActualWidth - 28 - g.Where((c, i) => i != column).Sum(c => c.Width);
            g[column].Width = Math.Max(min, Math.Floor(rest));
        }
    }
}
