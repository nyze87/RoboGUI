using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Serialization;

namespace RoboGui
{
    /// <summary>Where RoboGUI keeps its own files.</summary>
    public static class Store
    {
#if TEST
        // Tests never touch the real history. A scheduled task has no way to inherit a variable, so this is an argument.
        public static readonly string TestRoot = (Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--data=")) ?? "--data=" + Path.Combine(Path.GetTempPath(), "RoboGUI-test")).Substring(7);
        public static readonly string Root = TestRoot;
#else
        public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RoboGUI");
#endif
        public static string Dir(string name) { var d = Path.Combine(Root, name); Directory.CreateDirectory(d); return d; }

        /// <summary>Writes to a temporary file first, so a reader never sees half a file.</summary>
        public static void Write(XmlSerializer ser, object o, string file)
        {
            var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var w = new StreamWriter(tmp, false, new UTF8Encoding(true))) ser.Serialize(w, o);
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
    }

    /// <summary>Deletion brake: notices when a run would delete an unusually large share of the target.</summary>
    public static class Brake
    {
        /// <summary>Share of the files in the target that would be deleted, in percent. Files Robocopy did not mention in the target are not counted.</summary>
        public static double Percent(Totals t) { return t.Extra == 0 ? 0 : 100.0 * t.Extra / (t.Extra + t.Present); }
        public static bool Hit(Job j, Totals t) { return j.Brake && Cmd.DeletesInTarget(j) && Percent(t) > j.BrakePercent; }
        /// <summary>Never rounds down to the limit, so the message cannot read "25% of 25%".</summary>
        public static string Text(Job j, Totals t)
        {
            return L.F("{0} of {1} files in the target would be deleted. That is {2}%, the limit is {3}%.", Fmt.Num(t.Extra), Fmt.Num(t.Extra + t.Present), Math.Ceiling(Percent(t)), j.BrakePercent);
        }
    }

    // ---------- History ----------
    public enum Result { Running, Ok, Notice, Errors, Failed, Stopped, NotStarted, Brake }

    public class HistoryError { public string Path; public int Code; public string Reason; }

    /// <summary>One run. Written when it starts and again when it ends, so a crash leaves a trace.</summary>
    public class HistoryEntry
    {
        public DateTime Started, Ended;
        public Result Result = Result.Running;
        public bool ListOnly, Planned;          // Planned: the numbers come from counting, nothing was changed
        public string Schedule = "", ScheduleId = "";
        public int ExitCode = -1, Pid; public long PidStart;
        public Totals Totals = new Totals();
        public string Detail = "";
        public List<HistoryError> Errors = new List<HistoryError>();
        public Job Job = new Job();
        [XmlIgnore] public string File;

        /// <summary>The program ended without recording a result, for example because the PC was shut down.</summary>
        [XmlIgnore] public bool Interrupted
        {
            get
            {
                if (Result != Result.Running) return false;
                try { using (var p = Process.GetProcessById(Pid)) try { return p.StartTime.Ticks != PidStart; } catch (System.ComponentModel.Win32Exception) { return false; } }
                catch { return true; }
            }
        }
        public bool Problem { get { return Result == Result.Errors || Result == Result.Failed || Result == Result.Brake || Interrupted; } }

        // for the list
        public string When { get { return Started.ToString("d", L.Culture) + " " + Started.ToString("HH:mm"); } }
        public string Level { get { return Interrupted || Result == Result.Errors || Result == Result.Failed ? "Bad" : Result == Result.Ok ? "Good" : Result == Result.Running ? "Run" : "Warn"; } }
        public string ResultText
        {
            get
            {
                if (Interrupted) return L.T("Interrupted");
                switch (Result)
                {
                    case Result.Running: return L.T("Running");
                    case Result.Ok: return L.T(ListOnly ? "Dry run" : "Finished");
                    case Result.Notice: return L.T(ListOnly ? "Dry run" : "Finished with a note");
                    case Result.Errors: return L.T("Finished with errors");
                    case Result.Failed: return L.T("Failed");
                    case Result.Stopped: return L.T("Stopped");
                    case Result.Brake: return L.T("Deletion brake");
                    default: return L.T("Not started");
                }
            }
        }
        public string ModeText { get { return L.T(Job.Mode == CopyMode.Mirror ? "Mirror" : Job.Mode == CopyMode.Move ? "Move" : "Copy"); } }
        public string Route { get { return Cmd.CleanPath(Job.Source) + "  →  " + Cmd.CleanPath(Job.Target); } }
        public string Origin { get { return Schedule.Length > 0 ? L.F("Schedule: {0}", Schedule) : L.T("Started by hand"); } }
        public string CopiedText { get { return Planned ? "–" : Fmt.Num(Totals.Copied); } }
        public string DeletedText { get { return Planned || !Cmd.DeletesInTarget(Job) ? "–" : Fmt.Num(Totals.Extra); } }
        public string ErrorText { get { return Fmt.Num(Math.Max(Totals.Failed, Errors.Count)); } }
        public string Duration { get { return Ended < Started ? "–" : Fmt.Clock(Ended - Started); } }
    }

    public static class History
    {
        const int Keep = 500, KeepErrors = 50;
        static readonly XmlSerializer Ser = new XmlSerializer(typeof(HistoryEntry));
        static string Folder { get { return Store.Dir("history"); } }
        static string SeenFile { get { return Path.Combine(Store.Root, "history-seen.txt"); } }
        static readonly Dictionary<string, Tuple<DateTime, HistoryEntry>> cache = new Dictionary<string, Tuple<DateTime, HistoryEntry>>();

        public static HistoryEntry Begin(Job job, bool listOnly, Schedule s)
        {
            var me = Process.GetCurrentProcess(); var now = DateTime.Now;
            var h = new HistoryEntry { Started = now, Job = job, ListOnly = listOnly, Pid = me.Id, PidStart = me.StartTime.Ticks };
            if (s != null) { h.Schedule = s.Name; h.ScheduleId = s.Id; }
            try
            {
                h.File = Path.Combine(Folder, now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".xml");
                foreach (var old in Files().Skip(Keep - 1)) File.Delete(old);
            }
            catch { }
            Save(h);
            return h;
        }

        /// <summary>Records a finished run. A history that cannot be written must never stop a job.</summary>
        public static void End(HistoryEntry h, Run run, Result? result = null, string detail = null)
        {
            h.Ended = DateTime.Now; h.Detail = detail ?? "";
            if (run != null)
                lock (run.Lock)
                {
                    int level; var text = run.Explain(out level);
                    if (detail == null) h.Detail = text + (run.LogError != null ? " " + L.F("The log could not be written: {0}", run.LogError) : "");
                    h.Result = result ?? (run.Stopped ? Result.Stopped : run.StartError != null || run.ExitCode < 0 || run.ExitCode >= 16 ? Result.Failed : (run.ExitCode & 8) != 0 ? Result.Errors : level > 0 || run.LogError != null ? Result.Notice : Result.Ok);
                    h.Totals = run.P.T.Clone(); h.Planned = run.ListOnly; h.ExitCode = run.ExitCode;
                    h.Errors = run.P.Errors.Values.Where(e => !e.Resolved).Take(KeepErrors).Select(e => new HistoryError { Path = e.Path, Code = e.Code, Reason = e.Reason }).ToList();
                }
            else { h.Result = result ?? Result.Failed; h.Planned = true; }
            Save(h);
        }

        static void Save(HistoryEntry h) { if (h.File == null) return; try { Store.Write(Ser, h, h.File); } catch { } }

        static IEnumerable<string> Files() { return Directory.GetFiles(Folder, "*.xml").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal); }

        /// <summary>All runs, newest first. Damaged files are left out.</summary>
        public static List<HistoryEntry> Load()
        {
            var list = new List<HistoryEntry>();
            string[] files; try { files = Files().Take(Keep).ToArray(); } catch { return list; }
            foreach (var f in files)
                try
                {
                    var t = File.GetLastWriteTimeUtc(f); Tuple<DateTime, HistoryEntry> c;
                    if (!cache.TryGetValue(f, out c) || c.Item1 != t)
                    {
                        HistoryEntry h; using (var r = new StreamReader(f, Encoding.UTF8)) h = (HistoryEntry)Ser.Deserialize(r);
                        if (Cmd.CheckChoices(h.Job) != null) continue;
                        h.File = f; cache[f] = c = Tuple.Create(t, h);
                    }
                    list.Add(c.Item2);
                }
                catch { }
            return list;
        }

        public static void Clear() { foreach (var h in Load().Where(x => x.Result != Result.Running || x.Interrupted)) try { File.Delete(h.File); } catch { } }

        /// <summary>Scheduled runs with a problem the user has not seen yet.</summary>
        public static List<HistoryEntry> Unseen(List<HistoryEntry> all)
        {
            var seen = Seen(); return all.Where(h => h.ScheduleId.Length > 0 && h.Problem && !seen.Contains(Path.GetFileName(h.File))).ToList();
        }
        static HashSet<string> Seen() { try { return new HashSet<string>(File.ReadAllLines(SeenFile)); } catch { return new HashSet<string>(); } }
        /// <summary>Remembers the problems shown by name. A run that is still going is not a problem yet and stays unseen.</summary>
        public static void MarkSeen(List<HistoryEntry> all)
        {
            if (Unseen(all).Count > 0) try { File.WriteAllLines(SeenFile, all.Where(h => h.ScheduleId.Length > 0 && h.Problem).Select(h => Path.GetFileName(h.File))); } catch { }
        }
    }

    // ---------- Schedule ----------
    /// <summary>A job that Windows starts at fixed times. Holds its own copy of the job settings.</summary>
    public class Schedule
    {
        public string Id = "", Name = "", Time = "20:00";
        public int Days = 127;                  // bit 0 = Monday
        public Job Job = new Job();

        [XmlIgnore] public bool Missing, Enabled; [XmlIgnore] public DateTime Next; [XmlIgnore] public HistoryEntry Last;
        public string Title { get { return Name; } }
        public string Route { get { return L.T(Job.Mode == CopyMode.Mirror ? "Mirror" : Job.Mode == CopyMode.Move ? "Move" : "Copy") + ":  " + Cmd.CleanPath(Job.Source) + "  →  " + Cmd.CleanPath(Job.Target); } }
        public string When { get { return L.F("{0} at {1}", Days == 127 ? L.T("Every day") : string.Join(", ", Scheduler.DayNames.Where((d, i) => (Days >> i & 1) == 1).Select(L.T)), Time); } }
        public string NextText { get { return Missing ? L.T("Task is missing in Windows") : !Enabled ? L.T("Paused") : Next.Year < 2000 ? "–" : Next.ToString("d", L.Culture) + " " + Next.ToString("HH:mm"); } }
        public string LastText { get { return Last == null ? L.T("Not run yet") : Last.When + ", " + Last.ResultText; } }
        public string Level { get { return Missing ? "Bad" : Last == null ? "Run" : Last.Level; } }
    }

    /// <summary>
    /// Creates Windows tasks through the Task Scheduler interface. The task starts RoboGUI and not Robocopy, so deletion brake and history always apply.
    /// It runs as the signed-in user without elevation: no password is stored, and no elevated task points to files the user can change.
    /// </summary>
    public static class Scheduler
    {
        public static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        static readonly string[] XmlDays = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };
        public const string Switch = "--run=";
        static readonly XmlSerializer Ser = new XmlSerializer(typeof(Schedule));
        static readonly Regex RxId = new Regex(@"\A[0-9a-f]{32}\z"), RxTime = new Regex(@"\A([01]?\d|2[0-3]):([0-5]\d)\z");

        static string FileOf(string id) { return Path.Combine(Store.Dir("schedules"), id + ".xml"); }
        static string Exe { get { return Assembly.GetExecutingAssembly().Location; } }

        /// <summary>Returns the time as HH:mm or null.</summary>
        public static string CleanTime(string s)
        {
            var m = RxTime.Match((s ?? "").Trim()); return m.Success ? m.Groups[1].Value.PadLeft(2, '0') + ":" + m.Groups[2].Value : null;
        }

        public static bool IsId(string id) { return RxId.IsMatch(id ?? ""); }

        /// <summary>Loads a schedule by its id only, so a task can never be pointed at a job file somewhere else.</summary>
        public static Schedule Load(string id)
        {
            if (!IsId(id)) throw new InvalidDataException(L.T("This schedule does not exist."));
            using (var r = new StreamReader(FileOf(id), Encoding.UTF8))
            {
                var s = (Schedule)Ser.Deserialize(r); var err = Cmd.CheckChoices(s.Job);
                if (err != null) throw new InvalidDataException(err);
                if (s.Id != id || CleanTime(s.Time) == null || (s.Days & 127) == 0) throw new InvalidDataException(L.T("The schedule file is damaged."));
                return s;
            }
        }

        static dynamic Folder()
        {
            dynamic svc = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            svc.Connect(); return svc.GetFolder("\\");
        }

        static string TaskName(Schedule s)
        {
            var n = Regex.Replace(s.Name, "[\\\\/:*?\"<>|\\p{C}]", " ").Trim(); if (n.Length > 80) n = n.Substring(0, 80);
            return "RoboGUI - " + n + " (" + s.Id.Substring(0, 8) + ")";
        }

        static dynamic Task(dynamic folder, Schedule s)
        {
            try { return folder.GetTask(TaskName(s)); } catch (FileNotFoundException) { return null; }
        }

        static string TaskXml(Schedule s, bool enabled)
        {
            var d = string.Concat(XmlDays.Where((x, i) => (s.Days >> i & 1) == 1).Select(x => "<" + x + "/>"));
            var args = Switch + s.Id + (L.Override.Length > 0 ? " --lang=" + (L.German ? "de" : "en") : "");
#if TEST
            args += " \"--data=" + Store.TestRoot + "\"";
#endif
            return "<?xml version=\"1.0\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
                + "<RegistrationInfo><Description>" + SecurityElement.Escape(L.T("Runs a RoboGUI job. Change or delete it in RoboGUI under “Schedule”.")) + "</Description></RegistrationInfo>"
                + "<Triggers><CalendarTrigger><StartBoundary>" + DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T" + CleanTime(s.Time) + ":00</StartBoundary><ScheduleByWeek><DaysOfWeek>" + d + "</DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek></CalendarTrigger></Triggers>"
                + "<Principals><Principal id=\"Author\"><UserId>" + WindowsIdentity.GetCurrent().User.Value + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>"
                + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
                + "<StartWhenAvailable>true</StartWhenAvailable><Enabled>" + (enabled ? "true" : "false") + "</Enabled><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority></Settings>"
                + "<Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(Exe) + "</Command><Arguments>" + SecurityElement.Escape(args) + "</Arguments></Exec></Actions></Task>";
        }

        static void Register(dynamic folder, Schedule s, bool enabled) { folder.RegisterTask(TaskName(s), TaskXml(s, enabled), 6, null, null, 3, null); } // 6 create or update, 3 interactive token

        /// <summary>Saves a schedule and creates its task. An existing schedule with the same id is replaced.</summary>
        public static void Save(Schedule s)
        {
            bool isNew = s.Id.Length == 0; if (isNew) s.Id = Guid.NewGuid().ToString("N");
            var file = FileOf(s.Id); var folder = Folder();
            Schedule old = null; if (!isNew) try { old = Load(s.Id); } catch { }
            Store.Write(Ser, s, file);
            try { Register(folder, s, true); }
            catch { if (old != null) Store.Write(Ser, old, file); else File.Delete(file); throw; } // the task keeps running what it ran before
        }

        public static void Delete(Schedule s)
        {
            var f = Folder(); if (Task(f, s) != null) f.DeleteTask(TaskName(s), 0);
            File.Delete(FileOf(s.Id));
        }

        public static void SetEnabled(Schedule s, bool on) { var f = Folder(); var t = Task(f, s); if (t == null) Register(f, s, on); else t.Enabled = on; }
        public static void RunNow(Schedule s) { var f = Folder(); if (Task(f, s) == null) Register(f, s, true); Task(f, s).Run(null); }

        /// <summary>All schedules with their state in Windows.</summary>
        public static List<Schedule> All(List<HistoryEntry> history)
        {
            var list = new List<Schedule>(); dynamic folder = null;
            foreach (var file in Directory.GetFiles(Store.Dir("schedules"), "*.xml"))
            {
                Schedule s; try { s = Load(Path.GetFileNameWithoutExtension(file)); } catch { continue; }
                folder = folder ?? Folder();
                var t = Task(folder, s); s.Missing = t == null; s.Last = history.FirstOrDefault(h => h.ScheduleId == s.Id);
                if (t != null)
                {
                    s.Enabled = t.Enabled; s.Next = t.NextRunTime;
                    // The program file was moved or renamed since: point the task to the file in use now.
                    string cmd = t.Definition.Actions[1].Path;
                    if (!File.Exists(cmd)) try { Register(folder, s, s.Enabled); } catch { }
                }
                list.Add(s);
            }
            return list.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    /// <summary>Runs a scheduled job without a window. Whatever the window would ask about stops the run here.</summary>
    public static class Unattended
    {
        public const int Good = 0, WithErrors = 1, NotRun = 2, BrakeHit = 3;

        public static int Execute(string id)
        {
            Schedule s;
            try { s = Scheduler.Load(id); }
            catch (Exception ex) { History.End(History.Begin(new Job(), false, new Schedule { Id = Scheduler.IsId(id) ? id : "?", Name = "?" }), null, Result.Failed, ex.Message); return NotRun; }
            var h = History.Begin(s.Job, false, s); Run run = null;
            Native.SetThreadExecutionState(0x80000001); // keep the PC awake
            try
            {
                var job = s.Job; var err = Cmd.Validate(job);
                if (err != null) { History.End(h, null, Result.Failed, err); return NotRun; }
                if (Cmd.DeletesInTarget(job))
                {
                    run = new Run(job, true); run.Execute(false);
                    var t = run.P.T;
                    if (run.StartError != null || run.ExitCode < 0 || run.ExitCode >= 16) { History.End(h, run); return NotRun; }
                    string stop = null;
                    if (t.Extra + t.ExtraDirs > 0 && t.Copied + t.Skipped == 0) stop = L.T("Not a single file was found in the source, so everything in the target would be deleted. Check that the source folder is correct.");
                    else if (Brake.Hit(job, t)) stop = Brake.Text(job, t);
                    else if (job.Brake && (run.ExitCode & 8) != 0) stop = L.T("Parts of the source could not be read, so the deletion brake cannot tell how much would be deleted. Exclude these folders or fix the access.");
                    if (stop != null) { History.End(h, run, Result.Brake, stop + " " + L.T("Nothing was changed.")); return BrakeHit; }
                }
                run = new Run(job, false); run.Execute(true);
                History.End(h, run);
                return h.Result == Result.Failed ? NotRun : h.Result == Result.Errors ? WithErrors : Good;
            }
            catch (Exception ex) { History.End(h, run, Result.Failed, ex.Message); return NotRun; }
            finally { Native.SetThreadExecutionState(0x80000000); }
        }
    }
}
