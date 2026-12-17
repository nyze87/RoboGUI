using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Serialization;

namespace RobocopyGui
{
    public enum CopyMode { Copy, Mirror, Move }

    /// <summary>Alle Einstellungen eines Auftrags. Wird als XML gespeichert.</summary>
    public class Job
    {
        public string Source = "";
        public string Target = "";
        public CopyMode Mode = CopyMode.Copy;
        public bool Subdirs = true;
        public bool EmptyDirs = true;
        public string Files = "";
        public string ExcludeFiles = "";
        public string ExcludeDirs = "";
        public int MaxAgeDays = 0;
        public bool SkipOlder = false;       // /XO
        public bool SkipJunctions = true;    // /XJ
        public int Threads = 8;              // /MT
        public int Retries = 3;              // /R
        public int Wait = 10;                // /W
        public string Access = "";           // "", Z, B, ZB
        public bool Unbuffered = false;      // /J
        public bool Compress = false;        // /COMPRESS
        public bool FatTimes = false;        // /FFT
        public string CopyFlags = "DAT";     // DAT, DATS, DATSOU
        public bool DirTimes = true;         // /DCOPY:DAT
        public string Extra = "";
        public bool Prescan = true;
        public bool LogEnabled = false;
        public bool LogAppend = true;
        public string LogFile = "";

        static readonly XmlSerializer Ser = new XmlSerializer(typeof(Job));
        public void Save(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
            using (var w = new StreamWriter(file, false, new UTF8Encoding(true))) Ser.Serialize(w, this);
        }
        public static Job Load(string file)
        {
            using (var r = new StreamReader(file, Encoding.UTF8)) return (Job)Ser.Deserialize(r);
        }
    }

    public static class Cmd
    {
        public static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "robocopy.exe");

        // Schalter, die die Oberfläche selbst setzt oder mit denen sie nicht arbeiten kann.
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "/L","/LOG","/UNILOG","/TEE","/UNICODE","/NP","/ETA","/NS","/NC","/NFL","/NDL","/NJH","/NJS","/BYTES","/FP","/V","/X","/TS",
            "/MON","/MOT","/JOB","/SAVE","/QUIT","/NOSD","/NODD" };

        public static string CleanPath(string p)
        {
            p = (p ?? "").Trim().Trim('"').Trim().Replace('/', '\\');
            if (p.Length == 0) return p;
            var t = p.TrimEnd('\\');
            return t.Length == 2 && t[1] == ':' ? t + "\\" : t;
        }

        /// <summary>Anführungszeichen setzen. "D:\" darf nie in Anführungszeichen stehen, sonst maskiert der Backslash das Ende.</summary>
        public static string Quote(string p)
        {
            p = CleanPath(p);
            return p.EndsWith("\\") ? p : "\"" + p + "\"";
        }

        public static List<string> SplitList(string s)
        {
            return (s ?? "").Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().Trim('"').Trim()).Where(x => x.Length > 0).ToList();
        }

        public static List<string> Tokens(string s)
        {
            return Regex.Matches(s ?? "", "(?:\"[^\"]*\"|[^\\s\"])+").Cast<Match>().Select(m => m.Value).ToList();
        }

        static string SwitchName(string token)
        {
            int i = token.IndexOfAny(new[] { ':', '+' });
            return i > 0 ? token.Substring(0, i) : token;
        }

        public static bool HasSwitch(Job j, string name)
        {
            return Tokens(j.Extra).Any(t => SwitchName(t).Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        public static bool DeletesInTarget(Job j) { return j.Mode == CopyMode.Mirror || HasSwitch(j, "/MIR") || HasSwitch(j, "/PURGE"); }
        public static bool DeletesInSource(Job j) { return j.Mode == CopyMode.Move || HasSwitch(j, "/MOV") || HasSwitch(j, "/MOVE"); }
        public static bool NeedsAdmin(Job j)
        {
            return j.Access == "B" || j.Access == "ZB" || j.CopyFlags == "DATSOU" || HasSwitch(j, "/B") || HasSwitch(j, "/ZB") || HasSwitch(j, "/COPYALL");
        }
        public static bool IsMultiThreaded(Job j) { return j.Threads > 1 && !HasSwitch(j, "/IPG") && !HasSwitch(j, "/EFSRAW") && !HasSwitch(j, "/LFSM") || HasSwitch(j, "/MT"); }

        static List<string> Core(Job j)
        {
            var a = new List<string> { Quote(j.Source), Quote(j.Target) };
            a.AddRange(SplitList(j.Files).Select(Quote));
            if (j.Mode == CopyMode.Mirror) a.Add("/MIR");
            else
            {
                if (j.Subdirs) a.Add(j.EmptyDirs || j.Mode == CopyMode.Move ? "/E" : "/S");
                if (j.Mode == CopyMode.Move) a.Add(j.Subdirs ? "/MOVE" : "/MOV");
            }
            if (j.CopyFlags == "DATSOU") a.Add("/COPYALL");
            else if (j.CopyFlags != "DAT") a.Add("/COPY:" + j.CopyFlags);
            if (j.DirTimes) a.Add("/DCOPY:DAT");
            if (IsMultiThreaded(j) && !HasSwitch(j, "/MT")) a.Add("/MT:" + Math.Min(128, j.Threads));
            a.Add("/R:" + j.Retries);
            a.Add("/W:" + j.Wait);
            if (!string.IsNullOrEmpty(j.Access)) a.Add("/" + j.Access);
            if (j.Unbuffered) a.Add("/J");
            if (j.Compress) a.Add("/COMPRESS");
            if (j.FatTimes) a.Add("/FFT");
            if (j.SkipJunctions) a.Add("/XJ");
            if (j.SkipOlder) a.Add("/XO");
            if (j.MaxAgeDays > 0) a.Add("/MAXAGE:" + j.MaxAgeDays);
            a.AddRange(Tokens(j.Extra));
            var xf = SplitList(j.ExcludeFiles); if (xf.Count > 0) { a.Add("/XF"); a.AddRange(xf.Select(Quote)); }
            var xd = SplitList(j.ExcludeDirs); if (xd.Count > 0) { a.Add("/XD"); a.AddRange(xd.Select(Quote)); }
            return a;
        }

        /// <summary>So wird Robocopy von der Oberfläche gestartet.</summary>
        public static string RunArgs(Job j, bool listOnly)
        {
            return (listOnly ? "/L " : "") + "/V /FP /BYTES /UNICODE " + string.Join(" ", Core(j));
        }

        /// <summary>Gleichwertiger Befehl zum Kopieren in ein Skript.</summary>
        public static string Display(Job j)
        {
            var a = Core(j);
            var s = "robocopy " + string.Join(" ", a.Take(2));
            if (j.LogEnabled && CleanPath(j.LogFile).Length > 0)
                a.Insert(2 + SplitList(j.Files).Count, "/NP /TEE /UNILOG" + (j.LogAppend ? "+" : "") + ":" + Quote(j.LogFile));
            return s + " " + string.Join(" ", a.Skip(2));
        }

        static bool IsInside(string child, string parent)
        {
            return (child.TrimEnd('\\') + "\\").StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Liefert eine Fehlermeldung oder null. Greift auf Laufwerke zu, also nicht im Fenster-Thread aufrufen.</summary>
        public static string Validate(Job j)
        {
            string s = CleanPath(j.Source), t = CleanPath(j.Target);
            if (s.Length == 0) return "Bitte einen Quellordner angeben.";
            if (t.Length == 0) return "Bitte einen Zielordner angeben.";
            if (!Regex.IsMatch(s, @"^([A-Za-z]:\\|\\\\[^\\]+\\[^\\]+)")) return "Die Quelle muss ein vollständiger Pfad sein, zum Beispiel D:\\Daten oder \\\\Server\\Freigabe.";
            if (!Regex.IsMatch(t, @"^([A-Za-z]:\\|\\\\[^\\]+\\[^\\]+)")) return "Das Ziel muss ein vollständiger Pfad sein, zum Beispiel E:\\Backup oder \\\\Server\\Freigabe.";
            try { s = CleanPath(Path.GetFullPath(s)); t = CleanPath(Path.GetFullPath(t)); }
            catch (Exception ex) { return "Ungültiger Pfad: " + ex.Message; }
            if (s.Equals(t, StringComparison.OrdinalIgnoreCase)) return "Quelle und Ziel sind derselbe Ordner.";
            if (IsInside(t, s) && !SplitList(j.ExcludeDirs).Any(x => CleanPath(x).Equals(t, StringComparison.OrdinalIgnoreCase)))
                return "Das Ziel liegt innerhalb der Quelle. Wähle ein anderes Ziel oder trag den Zielordner mit vollem Pfad bei „Ordner auslassen“ ein.";
            if (IsInside(s, t) && DeletesInTarget(j)) return "Die Quelle liegt innerhalb des Ziels. Beim Spiegeln würde die Quelle dabei gelöscht.";
            foreach (var tok in Tokens(j.Extra))
                if (Reserved.Contains(SwitchName(tok))) return "Der Schalter " + tok + " geht hier nicht: Die Oberfläche setzt ihn selbst oder kann damit keinen Status anzeigen.";
            if (j.LogEnabled && CleanPath(j.LogFile).Length == 0) return "Bitte eine Protokolldatei angeben oder das Protokoll abschalten.";
            if (!Directory.Exists(s)) return "Der Quellordner ist nicht erreichbar: " + s;
            var root = Path.GetPathRoot(t);
            if (!Directory.Exists(root)) return "Das Ziel ist nicht erreichbar: " + root;
            return null;
        }
    }

    public enum Kind { Copied, Skipped, Extra, Error, Folder }

    public class Entry
    {
        public Kind Kind { get; set; }
        public string Time { get; set; }
        public string Status { get; set; }
        public string Reason { get; set; }
        public long Size { get; set; }
        public string SizeText { get { return Size < 0 ? "" : Fmt.Bytes(Size); } }
        public string Path { get; set; }
        /// <summary>Pfad ab Quelle oder Ziel, damit in der Liste der Dateiname sichtbar bleibt.</summary>
        public string Rel { get; set; }
        // nur bei Fehlern
        public int Code;
        public int Attempts;
        public bool Resolved;
        public bool Done { get { return Resolved; } }
    }

    public class Totals
    {
        public long Copied, CopiedBytes, Skipped, SkippedBytes, Extra, ExtraBytes, ExtraDirs, NewDirs, Dirs, Failed, Mismatch;
        public Totals Clone() { return (Totals)MemberwiseClone(); }
    }

    /// <summary>Beschriftungen direkt aus robocopy.exe, damit die Auswertung in jeder Windows-Sprache klappt.</summary>
    static class Labels
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern int LoadString(IntPtr h, uint id, StringBuilder b, int n);

        static readonly Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static readonly string Retry, ErrorWord;

        static Labels()
        {
            var h = LoadLibraryEx(Cmd.Exe, IntPtr.Zero, 0x22);
            // Reihenfolge zählt: bei gleichem Text gewinnt der erste Eintrag.
            foreach (var basis in new[] { 4100, 4200, 4300, 4400, 4500, 4600 })
                for (int i = 2; i < 20; i++)
                {
                    var s = Get(h, basis + i);
                    if (s.Length > 0 && s[0] != '<' && !map.ContainsKey(s)) map[s] = basis + i;
                }
            Retry = Get(h, 225); ErrorWord = Get(h, 156);
        }
        static string Get(IntPtr h, int id)
        {
            var b = new StringBuilder(1024);
            return h != IntPtr.Zero && LoadString(h, (uint)id, b, b.Capacity) > 0 ? b.ToString().Trim() : "";
        }
        public static int Find(string label) { int v; return map.TryGetValue(label, out v) ? v : 0; }
    }

    /// <summary>Zerlegt den Ausgabestrom von Robocopy. Nicht threadsicher, der Aufrufer sperrt.</summary>
    public class Parser
    {
        static readonly Regex RxError = new Regex(@"^\s*\d{4}/\d\d/\d\d \d\d:\d\d:\d\d \S+ (\d+) \(0x[0-9A-Fa-f]{8}\) (.*)$", RegexOptions.Compiled);
        static readonly Regex RxRow = new Regex(@"^[^\t]*?:\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*$", RegexOptions.Compiled);
        static readonly Regex RxPct = new Regex(@"^\s*(\d{1,3}(?:\.\d)?)%\s*$", RegexOptions.Compiled);
        static readonly Regex RxDir = new Regex(@"^(.*?)\s*(-?\d+)$", RegexOptions.Compiled);
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly Encoding Oem = Encoding.GetEncoding(GetOEMCP());
        [DllImport("kernel32")] static extern int GetOEMCP();

        readonly bool list, mt, xo, xn, xc, isSame, isTweaked, purge;
        readonly string source, target;
        readonly MemoryStream seg = new MemoryStream();
        bool first = true;

        public readonly Totals T = new Totals();
        public readonly List<long[]> Summary = new List<long[]>();
        public readonly Dictionary<string, Entry> Errors = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        public Action<Entry> OnEntry = e => { };
        public Action<string> OnLine = s => { };
        public readonly List<string> Messages = new List<string>();

        // aktuelle Datei
        public string CurPath; public long CurSize; public double CurPct; public string CurDir = "";
        public bool WaitingForRetry;
        int curId; bool curCopy, sawPct;
        Entry lastError; bool expectMessage;

        public Parser(Job j, bool listOnly)
        {
            list = listOnly; mt = Cmd.IsMultiThreaded(j); purge = Cmd.DeletesInTarget(j);
            xo = j.SkipOlder || Cmd.HasSwitch(j, "/XO"); xn = Cmd.HasSwitch(j, "/XN"); xc = Cmd.HasSwitch(j, "/XC");
            isSame = Cmd.HasSwitch(j, "/IS"); isTweaked = Cmd.HasSwitch(j, "/IT");
            source = Cmd.CleanPath(j.Source).TrimEnd('\\') + "\\";
            target = Cmd.CleanPath(j.Target).TrimEnd('\\') + "\\";
        }

        public void Feed(byte[] b, int n)
        {
            int i = 0;
            if (first && n > 0) { first = false; if (n > 1 && b[0] == 0xFF && b[1] == 0xFE) i = 2; }
            for (; i < n; i++)
            {
                if (b[i] == 13 || b[i] == 10) Flush(); else seg.WriteByte(b[i]);
            }
            // Der Prozentwert wird erst mit dem nächsten \r abgeschlossen; vorab anzeigen.
            if (seg.Length > 1 && seg.Length < 10) TryPercent(Encoding.ASCII.GetString(seg.GetBuffer(), 0, (int)seg.Length));
        }

        public void End() { Flush(); FinishCurrent(); }

        void Flush()
        {
            if (seg.Length == 0) return;
            string s;
            try { s = Utf8.GetString(seg.GetBuffer(), 0, (int)seg.Length); }
            catch (DecoderFallbackException) { s = Oem.GetString(seg.GetBuffer(), 0, (int)seg.Length); }
            seg.SetLength(0);
            s = s.Replace("\0", ""); // die Zeile "Optionen" enthält mit /UNICODE Nullzeichen
            if (s.Length < 12 && TryPercent(s)) return;
            if (s.Trim().Length == 0) return;
            OnLine(s);
            Line(s);
        }

        bool TryPercent(string s)
        {
            var m = RxPct.Match(s);
            if (!m.Success) return false;
            CurPct = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            sawPct = true; WaitingForRetry = false;
            return true;
        }

        void Line(string s)
        {
            if (s[0] == '\t')
            {
                var p = s.Split('\t');
                if (p.Length >= 5 && p[2].Length == 0) { File(p[1].Trim(), p[3].Trim(), p[4]); return; }
                if (p.Length == 3 && p[2].EndsWith("\\")) { Dir(p[1], p[2]); return; }
                return;
            }
            var e = RxError.Match(s);
            if (e.Success) { Error(int.Parse(e.Groups[1].Value), e.Groups[2].Value.Trim()); return; }
            if (expectMessage) { expectMessage = false; lastError.Reason = s.Trim(); return; }
            if (s.StartsWith("-----")) { FinishCurrent(); return; }
            if (Labels.Retry.Length > 0 && s.Contains(Labels.Retry)) { WaitingForRetry = true; return; }
            var r = RxRow.Match(s);
            if (r.Success && Summary.Count < 3)
            {
                FinishCurrent();
                var v = new long[6]; bool ok = true;
                for (int i = 0; i < 6; i++) ok &= long.TryParse(r.Groups[i + 1].Value, out v[i]);
                if (ok) Summary.Add(v);
                return;
            }
            if (Labels.ErrorWord.Length > 0 && s.TrimStart().StartsWith(Labels.ErrorWord + ":", StringComparison.OrdinalIgnoreCase)) Messages.Add(s.Trim());
        }

        bool WillCopy(int id)
        {
            switch (id)
            {
                case 4102: return true;
                case 4105: return !xn;
                case 4106: return !xo;
                case 4107: case 4109: return !xc;
                case 4108: return isTweaked;
                case 4110: return isSame;
            }
            return false;
        }

        void File(string label, string size, string path)
        {
            if (Labels.Retry.Length > 0 && path.EndsWith(" " + Labels.Retry)) path = path.Substring(0, path.Length - Labels.Retry.Length - 1); // so meldet /MT den neuen Versuch
            FinishCurrent();
            int id = Labels.Find(label);
            long bytes; long.TryParse(size.Split(' ')[0], out bytes);
            if (id >= 4500 && id < 4600 || (id == 0 && path.StartsWith(target, StringComparison.OrdinalIgnoreCase)))
            {
                T.Extra++; T.ExtraBytes += bytes;
                OnEntry(New(Kind.Extra, ExtraText(), "nicht in der Quelle", bytes, path));
                return;
            }
            CurPath = path; CurSize = bytes; CurPct = 0; curId = id; sawPct = false; WaitingForRetry = false;
            curCopy = id == 0 || WillCopy(id);
            if (!curCopy || list) FinishCurrent();
        }

        string ExtraText() { return purge ? (list ? "Würde gelöscht" : "Gelöscht") : "Nur im Ziel"; }

        void Dir(string label, string path)
        {
            FinishCurrent();
            var m = RxDir.Match(label);
            int id = Labels.Find((m.Success ? m.Groups[1].Value : label).Trim());
            if (id >= 4400 && id < 4500) { T.ExtraDirs++; OnEntry(New(Kind.Extra, ExtraText(), "Ordner, nicht in der Quelle", -1, path)); return; }
            CurDir = path; T.Dirs++;
            if (id == 4302) { T.NewDirs++; OnEntry(New(Kind.Folder, list ? "Neuer Ordner (geplant)" : "Neuer Ordner", "", -1, path)); }
            else if (id == 4313) OnEntry(New(Kind.Skipped, "Übersprungen", "Ordner ausgeschlossen", -1, path));
        }

        void FinishCurrent()
        {
            if (CurPath == null) return;
            var copied = curCopy;
            // "Geändert" steht für zwei Fälle, von denen einer nicht kopiert wird. Ohne Prozentanzeige wurde nichts übertragen.
            if (copied && !list && !mt && CurSize > 0 && !sawPct) copied = false;
            if (copied) { T.Copied++; T.CopiedBytes += CurSize; } else { T.Skipped++; T.SkippedBytes += CurSize; }
            OnEntry(New(copied ? Kind.Copied : Kind.Skipped, copied ? (list ? "Würde kopiert" : "Kopiert") : "Übersprungen", Reason(curId), CurSize, CurPath));
            Entry err;
            if (copied && Errors.TryGetValue(CurPath, out err)) { err.Resolved = true; err.Status = "Erledigt nach Wiederholung"; }
            CurPath = null; CurPct = 0;
        }

        static string Reason(int id)
        {
            switch (id)
            {
                case 4102: return "neu";
                case 4105: case 4205: return "Quelle ist neuer";
                case 4106: case 4206: return "Quelle ist älter";
                case 4107: case 4109: case 4207: case 4209: return "geändert";
                case 4108: case 4208: return "nur Attribute anders";
                case 4110: case 4210: return "unverändert";
                case 4202: return "nicht im Ziel vorhanden";
                case 4203: case 4204: return "im Ziel gibt es einen Ordner mit diesem Namen";
                case 4211: case 4212: return "Attribut ausgeschlossen";
                case 4213: return "Name ausgeschlossen";
                case 4214: return "zu groß";
                case 4215: return "zu klein";
                case 4216: return "zu alt";
                case 4217: return "zu neu";
                case 4218: return "Verknüpfung ausgeschlossen";
                case 4605: case 4606: case 4607: case 4609: case 4610: return "nur Rechte/Zeit korrigiert";
            }
            return "";
        }

        void Error(int code, string text)
        {
            // Text ist "<Vorgang> <Pfad>"; der Vorgang ist übersetzt, der Pfad beginnt mit X:\ oder \\
            var m = Regex.Match(text, @"(?:\\\\|[A-Za-z]:\\).*$");
            var path = m.Success ? m.Value.Trim() : text;
            if (CurPath != null && (!mt || CurPath.Equals(path, StringComparison.OrdinalIgnoreCase))) { CurPath = null; CurPct = 0; }
            Entry en;
            if (!Errors.TryGetValue(path, out en))
            {
                en = New(Kind.Error, "Fehler " + code, "", -1, path);
                Errors[path] = en; OnEntry(en);
            }
            en.Code = code; en.Attempts++; en.Resolved = false; en.Time = DateTime.Now.ToString("HH:mm:ss");
            en.Status = "Fehler " + code + (en.Attempts > 1 ? " (" + en.Attempts + " Versuche)" : "");
            lastError = en; expectMessage = true;
        }

        public string Short(string path)
        {
            foreach (var root in new[] { source, target })
                if (path.Length > root.Length && path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return path.Substring(root.Length);
            return path;
        }

        Entry New(Kind k, string status, string reason, long size, string path)
        {
            return new Entry { Kind = k, Status = status, Reason = reason, Size = size, Path = path, Rel = Short(path), Time = DateTime.Now.ToString("HH:mm:ss") };
        }
    }

    /// <summary>Startet Robocopy und hält den Stand fest.</summary>
    public class Run
    {
        const int Cap = 5000; // je Art; ältere Zeilen fallen aus der Anzeige, gezählt wird alles
        public readonly object Lock = new object();
        public readonly Job Job;
        public readonly bool ListOnly;
        public readonly Parser P;
        public readonly Dictionary<Kind, Queue<Entry>> Items = new Dictionary<Kind, Queue<Entry>>();
        public readonly Queue<string> Raw = new Queue<string>();
        public int Version;
        public bool Stopped { get; private set; }
        public bool Paused { get; private set; }
        public int ExitCode { get; private set; }
        public string StartError { get; private set; }
        public string LogError { get; private set; }
        Process proc; StreamWriter log; IntPtr jobObject;

        public Run(Job job, bool listOnly)
        {
            Job = job; ListOnly = listOnly; ExitCode = -1;
            foreach (Kind k in Enum.GetValues(typeof(Kind))) Items[k] = new Queue<Entry>();
            P = new Parser(job, listOnly);
            P.OnEntry = e => { var q = Items[e.Kind]; q.Enqueue(e); if (q.Count > Cap) q.Dequeue(); Version++; };
            P.OnLine = s =>
            {
                Raw.Enqueue(s.Replace("\t", "  ")); if (Raw.Count > Cap) Raw.Dequeue();
                if (log != null) try { log.WriteLine(s); } catch (Exception ex) { LogError = ex.Message; log = null; }
            };
        }

        /// <summary>Läuft bis zum Ende durch; im Hintergrund aufrufen.</summary>
        public void Execute(bool writeLog)
        {
            try
            {
                if (writeLog && Job.LogEnabled) OpenLog();
                bool console = HiddenConsole.Ensure();
                var psi = new ProcessStartInfo(Cmd.Exe, Cmd.RunArgs(Job, ListOnly))
                {
                    UseShellExecute = false, CreateNoWindow = !console, RedirectStandardOutput = true, RedirectStandardInput = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System)
                };
                lock (Lock)
                {
                    if (Stopped) return;
                    proc = Process.Start(psi);
                    jobObject = Native.KillWithParent(proc.Handle);
                }
                proc.StandardInput.Close();
                var s = proc.StandardOutput.BaseStream; var buf = new byte[65536]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) lock (Lock) P.Feed(buf, n);
                proc.WaitForExit();
                lock (Lock) { if (!Stopped) P.End(); ExitCode = proc.ExitCode; ApplySummary(); }
            }
            catch (Exception ex) { StartError = ex.Message; }
            finally
            {
                if (log != null) try { log.Dispose(); } catch { }
                if (jobObject != IntPtr.Zero) Native.CloseHandle(jobObject);
            }
        }

        void OpenLog()
        {
            try
            {
                var f = Cmd.CleanPath(Job.LogFile);
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                log = new StreamWriter(f, Job.LogAppend, new UTF8Encoding(true)) { AutoFlush = false };
            }
            catch (Exception ex) { LogError = ex.Message; }
        }

        void ApplySummary()
        {
            var r = P.Summary; var t = P.T;
            if (r.Count >= 2 && !Stopped)
            {
                // Spalten: Insgesamt, Kopiert, Übersprungen, Keine Übereinstimmung, Fehler, Extras
                if (!Cmd.IsMultiThreaded(Job)) t.NewDirs = r[0][1]; // mit /MT zählt Robocopy hier alle Ordner mit
                t.Dirs = r[0][0]; t.ExtraDirs = r[0][5];
                t.Copied = r[1][1]; t.Skipped = r[1][2]; t.Mismatch = r[1][3]; t.Failed = r[1][4] + r[0][4]; t.Extra = r[1][5];
                if (r.Count >= 3) { t.CopiedBytes = r[2][1]; t.SkippedBytes = r[2][2]; t.ExtraBytes = r[2][5]; }
                if (t.Failed == 0 && ExitCode < 8)
                    foreach (var e in P.Errors.Values.Where(x => !x.Resolved)) { e.Resolved = true; e.Status = "Erledigt nach Wiederholung"; }
            }
            else t.Failed = P.Errors.Values.Count(e => !e.Resolved);
        }

        public long BytesWritten()
        {
            Native.IO_COUNTERS c;
            try { return proc != null && !proc.HasExited && Native.GetProcessIoCounters(proc.Handle, out c) ? (long)c.Write : 0; }
            catch { return 0; }
        }

        public void Stop()
        {
            lock (Lock) { Stopped = true; if (proc == null) return; }
            try { if (!proc.HasExited) proc.Kill(); } catch { }
        }

        public void TogglePause()
        {
            try
            {
                if (proc == null || proc.HasExited) return;
                if (Paused) Native.NtResumeProcess(proc.Handle); else Native.NtSuspendProcess(proc.Handle);
                Paused = !Paused;
            }
            catch { }
        }

        /// <summary>Erklärung des Rückgabewerts. stufe: 0 gut, 1 Hinweis, 2 Fehler</summary>
        public string Explain(out int level)
        {
            var t = P.T;
            if (StartError != null) { level = 2; return "Robocopy konnte nicht gestartet werden: " + StartError; }
            if (Stopped) { level = 1; return "Abgebrochen. Eine gerade kopierte Datei kann im Ziel unvollständig sein; ein neuer Lauf kopiert sie noch einmal."; }
            if (ExitCode >= 16 || ExitCode < 0)
            {
                level = 2;
                var m = P.Messages.Count > 0 ? string.Join(" ", P.Messages) : P.Errors.Values.Select(e => e.Reason + " " + Fmt.Hint(e.Code)).LastOrDefault();
                return "Robocopy hat den Auftrag nicht ausgeführt. " + m + (Cmd.NeedsAdmin(Job) ? " Für die gewählten Rechte oder den Zugriffsmodus braucht es Administratorrechte, siehe Knopf oben rechts." : "");
            }
            if ((ExitCode & 8) != 0) { level = 2; return Fmt.N(t.Failed, "Element konnte", "Elemente konnten") + " nicht kopiert werden. Die Gründe stehen unter „Fehler“."; }
            if ((ExitCode & 4) != 0) { level = 1; return "Im Ziel gibt es Ordner mit dem Namen einer Datei aus der Quelle oder umgekehrt. Diese Einträge wurden nicht kopiert."; }
            level = 0;
            var s = (ExitCode & 1) != 0 ? (ListOnly ? "Es gibt Dateien zu kopieren." : "Alle Dateien wurden kopiert.") : "Das Ziel war schon auf dem aktuellen Stand, es gab nichts zu kopieren.";
            if (Job.Mode == CopyMode.Move && t.Skipped > 0) s += " " + Fmt.N(t.Skipped, "übersprungene Datei liegt", "übersprungene Dateien liegen") + " noch in der Quelle.";
            if ((ExitCode & 2) != 0)
                s += Cmd.DeletesInTarget(Job) ? (ListOnly ? " Im Ziel würden überzählige Dateien oder Ordner gelöscht." : " Überzählige Dateien und Ordner im Ziel wurden gelöscht.")
                                              : " Im Ziel liegen zusätzliche Dateien oder Ordner, sie blieben unangetastet.";
            return s;
        }
    }

    /// <summary>
    /// Robocopy gibt Pfade in der Codepage seiner Konsole aus; mit 850 wird zum Beispiel aus € ein Fragezeichen.
    /// Darum bekommt es eine unsichtbare Konsole mit UTF-8, die es von uns erbt.
    /// </summary>
    static class HiddenConsole
    {
        [DllImport("kernel32", SetLastError = true)] static extern bool AttachConsole(int pid);
        [DllImport("kernel32")] static extern bool FreeConsole();
        [DllImport("kernel32")] static extern bool SetConsoleOutputCP(uint cp);
        [DllImport("kernel32")] static extern bool SetConsoleCP(uint cp);
        static bool? ok;
        public static bool Ensure()
        {
            if (ok.HasValue) return ok.Value;
            ok = false;
            Process host = null;
            try
            {
                host = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), "/d /q /k")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true });
                FreeConsole();
                for (int i = 0; i < 40 && ok == false; i++) { if (AttachConsole(host.Id)) ok = true; else Thread.Sleep(50); }
                if (ok == true) { SetConsoleCP(65001); if (!SetConsoleOutputCP(65001)) { FreeConsole(); ok = false; } }
            }
            catch { ok = false; }
            finally { if (host != null) try { host.Kill(); } catch { } }
            return ok.Value;
        }
    }

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct IO_COUNTERS { public ulong ReadOps, WriteOps, OtherOps, Read, Write, Other; }
        [DllImport("kernel32")] public static extern bool GetProcessIoCounters(IntPtr h, out IO_COUNTERS c);
        [DllImport("ntdll")] public static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll")] public static extern int NtResumeProcess(IntPtr h);
        [DllImport("kernel32")] public static extern uint SetThreadExecutionState(uint f);
        [DllImport("kernel32")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string n);
        [DllImport("kernel32")] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
        [DllImport("kernel32")] static extern bool SetInformationJobObject(IntPtr j, int cls, ref EXT i, int len);
        [StructLayout(LayoutKind.Sequential)] struct BASIC { public long A, B; public uint Flags; public UIntPtr Min, Max; public uint Act; public UIntPtr Aff; public uint Pri, Sch; }
        [StructLayout(LayoutKind.Sequential)] struct EXT { public BASIC Basic; public IO_COUNTERS Io; public UIntPtr M1, M2, M3, M4; }

        /// <summary>Wird die Oberfläche beendet, endet auch Robocopy. Es soll nichts unbemerkt weiterlaufen.</summary>
        public static IntPtr KillWithParent(IntPtr process)
        {
            var j = CreateJobObject(IntPtr.Zero, null);
            var e = new EXT(); e.Basic.Flags = 0x2000;
            SetInformationJobObject(j, 9, ref e, Marshal.SizeOf(typeof(EXT)));
            AssignProcessToJobObject(j, process);
            return j;
        }
    }

    public static class Fmt
    {
        static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");
        public static string Bytes(double b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB", "PB" }; int i = 0;
            while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
            return b.ToString(i == 0 || b >= 100 ? "0" : b >= 10 ? "0.0" : "0.00", De) + " " + u[i];
        }
        public static string Num(long n) { return n.ToString("N0", De); }
        public static string N(long n, string one, string many) { return Num(n) + " " + (n == 1 ? one : many); }
        public static string Clock(TimeSpan t) { return t.TotalHours >= 1 ? (int)t.TotalHours + t.ToString(@"\:mm\:ss") : t.ToString(@"m\:ss"); }
        public static string Rough(double sec)
        {
            if (sec < 10) return "wenige Sekunden";
            if (sec < 60) return "ca. " + Math.Ceiling(sec / 10) * 10 + " Sekunden";
            if (sec < 3600) return "ca. " + Math.Ceiling(sec / 60) + " Minuten";
            if (sec > 86400 * 3) return "mehrere Tage";
            return "ca. " + (int)(sec / 3600) + " Std. " + (int)(sec % 3600 / 60) + " Min.";
        }
        public static string Hint(int code)
        {
            switch (code)
            {
                case 5: return "Tipp: als Administrator starten oder Zugriffsmodus „Neustart + Sicherung“ (/ZB) wählen.";
                case 32: case 33: return "Tipp: Die Datei ist in einem Programm geöffnet. Programm schließen und erneut starten.";
                case 2: case 3: return "Tipp: Datei oder Ordner wurde während des Laufs verschoben oder gelöscht.";
                case 53: case 67: return "Tipp: Server oder Freigabe nicht gefunden. Namen und Netzwerk prüfen.";
                case 59: case 64: case 121: return "Tipp: Die Netzwerkverbindung wurde unterbrochen. Neustartmodus (/Z) hilft bei wackligen Leitungen.";
                case 112: return "Tipp: Auf dem Ziellaufwerk ist kein Platz mehr.";
                case 1314: return "Tipp: Dafür sind Administratorrechte nötig.";
            }
            return "";
        }
    }
}
