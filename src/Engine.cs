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

namespace RoboGui
{
    public enum CopyMode { Copy, Mirror, Move }

    /// <summary>All settings of a job. Stored as XML.</summary>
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
        public bool Brake = true;            // deletion brake
        public int BrakePercent = 25;

        static readonly XmlSerializer Ser = new XmlSerializer(typeof(Job));
        public void Save(string file)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
            using (var w = new StreamWriter(file, false, new UTF8Encoding(true))) Ser.Serialize(w, this);
        }
        public static Job Load(string file)
        {
            using (var r = new StreamReader(file, Encoding.UTF8))
            {
                var j = (Job)Ser.Deserialize(r); var err = Cmd.CheckChoices(j);
                if (err != null) throw new InvalidDataException(err);
                return j;
            }
        }
    }

    public static class Cmd
    {
        public static readonly string Exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "robocopy.exe");

        // Switches the GUI sets itself or cannot work with.
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "/L","/LOG","/UNILOG","/TEE","/UNICODE","/NP","/ETA","/NS","/NC","/NFL","/NDL","/NJH","/NJS","/BYTES","/FP","/V","/X","/TS",
            "/MON","/MOT","/JOB","/SAVE","/QUIT","/SD","/DD","/NOSD","/NODD" };

        public static string CleanPath(string p)
        {
            p = (p ?? "").Trim().Trim('"').Trim().Replace('/', '\\');
            if (p.Length == 0) return p;
            var t = p.TrimEnd('\\');
            return t.Length == 2 && t[1] == ':' ? t + "\\" : t;
        }

        /// <summary>Adds quotes. "D:\" must never be quoted, otherwise the backslash escapes the closing quote.</summary>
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
            token = token.Replace("\"", "");
            if (token.StartsWith("-", StringComparison.Ordinal)) token = "/" + token.Substring(1); // Robocopy accepts both
            int i = token.IndexOfAny(new[] { ':', '+' });
            return i > 0 ? token.Substring(0, i) : token;
        }

        // A switch without quotes, a plain value, or a quoted value that cannot be mistaken for a switch.
        static readonly Regex RxExtra = new Regex(@"\A\s*(?:(?:[/-][^\s""]*|[^\s""/-][^\s""]*|""[^\s""/-](?:[^""]*[^""\\])?"")(?:\s+|\z))*\z");
        static readonly Regex RxFullPath = new Regex(@"\A([A-Za-z]:\\|\\\\[^\\]+\\[^\\]+)");

        /// <summary>Permissions and access mode are inserted into the command, so only known values are allowed.</summary>
        public static string CheckChoices(Job j)
        {
            if (!new[] { "", "Z", "B", "ZB" }.Contains(j.Access ?? "")) return L.F("The job contains an invalid access mode: {0}", j.Access);
            if (!Regex.IsMatch(j.CopyFlags ?? "", @"\A[DATSOUX]+\z")) return L.F("The job contains invalid permissions: {0}", j.CopyFlags);
            if (j.BrakePercent < 1 || j.BrakePercent > 99) return L.F("The deletion brake must be between 1 and 99 percent: {0}", j.BrakePercent);
            return null;
        }

        /// <summary>No field may smuggle in a switch the GUI does not recognize, otherwise files could be deleted without a warning.</summary>
        static string CheckInjection(Job j)
        {
            var err = CheckChoices(j); if (err != null) return err;
            if (CleanPath(j.Source).Contains("\"") || CleanPath(j.Target).Contains("\"")) return L.T("Source and target must not contain quotation marks.");
            foreach (var x in SplitList(j.Files).Concat(SplitList(j.ExcludeFiles)).Concat(SplitList(j.ExcludeDirs)))
                if (x.Contains("\"") || x[0] == '-' || x[0] == '/') return L.F("This entry is not possible because Robocopy could read it as a switch: {0}", x);
            if (!RxExtra.IsMatch(j.Extra ?? "")) return L.T("“More switches” contains quotation marks in the wrong place. Only values may be quoted, not switches.");
            return null;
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

        /// <summary>The arguments the GUI uses to start Robocopy.</summary>
        public static string RunArgs(Job j, bool listOnly)
        {
            return (listOnly ? "/L " : "") + "/V /FP /BYTES /UNICODE " + string.Join(" ", Core(j));
        }

        /// <summary>Equivalent command to paste into a script.</summary>
        public static string Display(Job j)
        {
            var a = Core(j);
            var s = "robocopy " + string.Join(" ", a.Take(2));
            if (j.LogEnabled && CleanPath(j.LogFile).Length > 0)
                a.Insert(2 + SplitList(j.Files).Count, "/NP /TEE /UNILOG" + (j.LogAppend ? "+" : "") + ":" + Quote(j.LogFile));
            return s + " " + string.Join(" ", a.Skip(2));
        }

        /// <summary>The log can be opened with a click, so it must never be a file type that Windows would execute.</summary>
        public static bool IsLogFile(string path)
        {
            var p = CleanPath(path);
            return RxFullPath.IsMatch(p) && p.IndexOfAny(Path.GetInvalidPathChars()) < 0 && p.IndexOf(':', 2) < 0
                && (p.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        }

        static bool IsInside(string child, string parent)
        {
            return (child.TrimEnd('\\') + "\\").StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Returns an error message or null. Accesses drives, so do not call it on the UI thread.</summary>
        public static string Validate(Job j)
        {
            string s = CleanPath(j.Source), t = CleanPath(j.Target);
            if (s.Length == 0) return L.T("Please enter a source folder.");
            if (t.Length == 0) return L.T("Please enter a target folder.");
            if (!RxFullPath.IsMatch(s)) return L.T("The source must be a full path, for example D:\\Data or \\\\server\\share.");
            if (!RxFullPath.IsMatch(t)) return L.T("The target must be a full path, for example E:\\Backup or \\\\server\\share.");
            try { s = CleanPath(Path.GetFullPath(s)); t = CleanPath(Path.GetFullPath(t)); }
            catch (Exception ex) { return L.F("Invalid path: {0}", ex.Message); }
            if (s.Equals(t, StringComparison.OrdinalIgnoreCase)) return L.T("Source and target are the same folder.");
            if (IsInside(t, s) && !SplitList(j.ExcludeDirs).Any(x => CleanPath(x).Equals(t, StringComparison.OrdinalIgnoreCase)))
                return L.T("The target is inside the source. Choose another target, or enter the full target path under “Exclude folders”.");
            if (IsInside(s, t) && DeletesInTarget(j)) return L.T("The source is inside the target. Mirroring would delete the source.");
            var bad = CheckInjection(j); if (bad != null) return bad;
            foreach (var tok in Tokens(j.Extra))
                if (Reserved.Contains(SwitchName(tok))) return L.F("The switch {0} cannot be used here: RoboGUI sets it itself or cannot show a status with it.", tok);
            if (j.LogEnabled && CleanPath(j.LogFile).Length == 0) return L.T("Please enter a log file or turn off logging.");
            if (j.LogEnabled && !IsLogFile(j.LogFile)) return L.T("The log file must be a full path ending in .log or .txt.");
            if (!Directory.Exists(s)) return L.F("The source folder cannot be reached: {0}", s);
            var root = Path.GetPathRoot(t);
            if (!Directory.Exists(root)) return L.F("The target cannot be reached: {0}", root);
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
        /// <summary>Path relative to source or target, so the file name stays visible in the list.</summary>
        public string Rel { get; set; }
        // errors only
        public int Code;
        public int Attempts;
        public bool Resolved;
        public bool Done { get { return Resolved; } }
    }

    public class Totals
    {
        public long Copied, CopiedBytes, Skipped, SkippedBytes, Extra, ExtraBytes, ExtraDirs, NewDirs, Dirs, Failed, Mismatch;
        /// <summary>Files from the source that already exist in the target.</summary>
        public long Present;
        public Totals Clone() { return (Totals)MemberwiseClone(); }
    }

    /// <summary>Labels read directly from robocopy.exe, so parsing works in any Windows language.</summary>
    static class Labels
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string f, IntPtr h, uint flags);
        [DllImport("user32", CharSet = CharSet.Unicode)] static extern int LoadString(IntPtr h, uint id, StringBuilder b, int n);

        static readonly Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static readonly string Retry, ErrorWord;

        static Labels()
        {
            var h = LoadLibraryEx(Cmd.Exe, IntPtr.Zero, 0x22);
            // Order matters: if two texts are equal, the first entry wins.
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

    /// <summary>Parses the Robocopy output stream. Not thread-safe, the caller must lock.</summary>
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

        // current file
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
            // A percentage is only terminated by the next \r; show it early.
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
            s = s.Replace("\0", ""); // with /UNICODE, the "Options" line contains null characters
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
            if (Labels.Retry.Length > 0 && path.EndsWith(" " + Labels.Retry)) path = path.Substring(0, path.Length - Labels.Retry.Length - 1); // this is how /MT reports a retry
            FinishCurrent();
            int id = Labels.Find(label);
            long bytes; long.TryParse(size.Split(' ')[0], out bytes);
            if (id >= 4500 && id < 4600 || (id == 0 && path.StartsWith(target, StringComparison.OrdinalIgnoreCase)))
            {
                T.Extra++; T.ExtraBytes += bytes;
                OnEntry(New(Kind.Extra, ExtraText(), L.T("not in the source"), bytes, path));
                return;
            }
            CurPath = path; CurSize = bytes; CurPct = 0; curId = id; sawPct = false; WaitingForRetry = false;
            curCopy = id == 0 || WillCopy(id);
            if (!curCopy || list) FinishCurrent();
        }

        string ExtraText() { return L.T(purge ? (list ? "Would be deleted" : "Deleted") : "Only in target"); }

        void Dir(string label, string path)
        {
            FinishCurrent();
            var m = RxDir.Match(label);
            int id = Labels.Find((m.Success ? m.Groups[1].Value : label).Trim());
            if (id >= 4400 && id < 4500) { T.ExtraDirs++; OnEntry(New(Kind.Extra, ExtraText(), L.T("folder, not in the source"), -1, path)); return; }
            CurDir = path; T.Dirs++;
            if (id == 4302) { T.NewDirs++; OnEntry(New(Kind.Folder, L.T(list ? "New folder (planned)" : "New folder"), "", -1, path)); }
            else if (id == 4313) OnEntry(New(Kind.Skipped, L.T("Skipped"), L.T("folder excluded"), -1, path));
        }

        void FinishCurrent()
        {
            if (CurPath == null) return;
            var copied = curCopy;
            // "Changed" covers two cases, one of which is not copied. Without a percentage, nothing was transferred.
            if (copied && !list && !mt && CurSize > 0 && !sawPct) copied = false;
            if (curId >= 4105 && curId <= 4110 || curId >= 4205 && curId <= 4210 || curId >= 4605 && curId <= 4610) T.Present++;
            if (copied) { T.Copied++; T.CopiedBytes += CurSize; } else { T.Skipped++; T.SkippedBytes += CurSize; }
            OnEntry(New(copied ? Kind.Copied : Kind.Skipped, L.T(copied ? (list ? "Would be copied" : "Copied") : "Skipped"), Reason(curId), CurSize, CurPath));
            Entry err;
            if (copied && Errors.TryGetValue(CurPath, out err)) { err.Resolved = true; err.Status = L.T("Done after retry"); }
            CurPath = null; CurPct = 0;
        }

        static string Reason(int id)
        {
            switch (id)
            {
                case 4102: return L.T("new");
                case 4105: case 4205: return L.T("source is newer");
                case 4106: case 4206: return L.T("source is older");
                case 4107: case 4109: case 4207: case 4209: return L.T("changed");
                case 4108: case 4208: return L.T("only attributes differ");
                case 4110: case 4210: return L.T("unchanged");
                case 4202: return L.T("not present in the target");
                case 4203: case 4204: return L.T("the target has a folder with this name");
                case 4211: case 4212: return L.T("attribute excluded");
                case 4213: return L.T("name excluded");
                case 4214: return L.T("too large");
                case 4215: return L.T("too small");
                case 4216: return L.T("too old");
                case 4217: return L.T("too new");
                case 4218: return L.T("link excluded");
                case 4605: case 4606: case 4607: case 4609: case 4610: return L.T("only permissions/time corrected");
            }
            return "";
        }

        void Error(int code, string text)
        {
            // Text is "<operation> <path>"; the operation is localized, the path starts with X:\ or \\
            var m = Regex.Match(text, @"(?:\\\\|[A-Za-z]:\\).*$");
            var path = m.Success ? m.Value.Trim() : text;
            if (CurPath != null && (!mt || CurPath.Equals(path, StringComparison.OrdinalIgnoreCase))) { CurPath = null; CurPct = 0; }
            Entry en;
            if (!Errors.TryGetValue(path, out en))
            {
                en = New(Kind.Error, "", "", -1, path);
                Errors[path] = en; OnEntry(en);
            }
            en.Code = code; en.Attempts++; en.Resolved = false; en.Time = DateTime.Now.ToString("HH:mm:ss");
            en.Status = en.Attempts > 1 ? L.F("Error {0} ({1} attempts)", code, en.Attempts) : L.F("Error {0}", code);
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

    /// <summary>Starts Robocopy and tracks its state.</summary>
    public class Run
    {
        const int Cap = 5000; // per kind; older rows drop out of the view, but everything is counted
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

        /// <summary>Runs to completion; call it on a background thread.</summary>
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
                // Columns: total, copied, skipped, mismatch, failed, extras
                if (!Cmd.IsMultiThreaded(Job)) t.NewDirs = r[0][1]; // with /MT, Robocopy counts every folder here
                t.Dirs = r[0][0]; t.ExtraDirs = r[0][5];
                t.Copied = r[1][1]; t.Skipped = r[1][2]; t.Mismatch = r[1][3]; t.Failed = r[1][4] + r[0][4]; t.Extra = r[1][5];
                if (r.Count >= 3) { t.CopiedBytes = r[2][1]; t.SkippedBytes = r[2][2]; t.ExtraBytes = r[2][5]; }
                if (t.Failed == 0 && ExitCode < 8)
                    foreach (var e in P.Errors.Values.Where(x => !x.Resolved)) { e.Resolved = true; e.Status = L.T("Done after retry"); }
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

        /// <summary>Explains the exit code. Level: 0 good, 1 notice, 2 error</summary>
        public string Explain(out int level)
        {
            var t = P.T;
            if (StartError != null) { level = 2; return L.F("Robocopy could not be started: {0}", StartError); }
            if (Stopped) { level = 1; return L.T("Stopped. The file being copied may be incomplete in the target; a new run will copy it again."); }
            if (ExitCode >= 16 || ExitCode < 0)
            {
                level = 2;
                var m = P.Messages.Count > 0 ? string.Join(" ", P.Messages) : P.Errors.Values.Select(e => e.Reason + " " + Fmt.Hint(e.Code)).LastOrDefault();
                return L.T("Robocopy did not run the job.") + " " + m + (Cmd.NeedsAdmin(Job) ? " " + L.T("The selected permissions or access mode need administrator rights, see the button at the top right.") : "");
            }
            if ((ExitCode & 8) != 0) { level = 2; return L.P(t.Failed, "{0} item could not be copied. See “Errors” for the reasons.", "{0} items could not be copied. See “Errors” for the reasons."); }
            if ((ExitCode & 4) != 0) { level = 1; return L.T("The target has folders with the same name as a file in the source, or vice versa. These entries were not copied."); }
            level = 0;
            var s = L.T((ExitCode & 1) != 0 ? (ListOnly ? "There are files to copy." : "All files were copied.") : "The target was already up to date, there was nothing to copy.");
            if (Job.Mode == CopyMode.Move && t.Skipped > 0) s += " " + L.P(t.Skipped, "{0} skipped file is still in the source.", "{0} skipped files are still in the source.");
            if ((ExitCode & 2) != 0)
                s += " " + L.T(Cmd.DeletesInTarget(Job) ? (ListOnly ? "Extra files or folders in the target would be deleted." : "Extra files and folders in the target were deleted.")
                                              : "The target contains additional files or folders, they were left untouched.");
            return s;
        }
    }

    /// <summary>
    /// Robocopy writes paths in the code page of its console; with 850, for example, € becomes a question mark.
    /// So it inherits a hidden UTF-8 console from us.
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

        /// <summary>When the GUI exits, Robocopy exits too. Nothing should keep running unnoticed.</summary>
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
        public static string Bytes(double b)
        {
            string[] u = { "B", "KB", "MB", "GB", "TB", "PB" }; int i = 0;
            while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
            return b.ToString(i == 0 || b >= 100 ? "0" : b >= 10 ? "0.0" : "0.00", L.Culture) + " " + u[i];
        }
        public static string Num(long n) { return n.ToString("N0", L.Culture); }
        public static string N(long n, string one, string many) { return Num(n) + " " + L.T(n == 1 ? one : many); }
        public static string Clock(TimeSpan t) { return t.TotalHours >= 1 ? (int)t.TotalHours + t.ToString(@"\:mm\:ss") : t.ToString(@"m\:ss"); }
        public static string Rough(double sec)
        {
            if (sec < 10) return L.T("a few seconds");
            if (sec < 60) return L.F("about {0} seconds", Math.Ceiling(sec / 10) * 10);
            if (sec < 3600) return L.F("about {0} minutes", Math.Ceiling(sec / 60));
            if (sec > 86400 * 3) return L.T("several days");
            return L.F("about {0} h {1} min", (int)(sec / 3600), (int)(sec % 3600 / 60));
        }
        public static string Hint(int code)
        {
            switch (code)
            {
                case 5: return L.T("Tip: run as administrator or choose the access mode “Restartable + backup” (/ZB).");
                case 32: case 33: return L.T("Tip: the file is open in a program. Close the program and start again.");
                case 2: case 3: return L.T("Tip: the file or folder was moved or deleted during the run.");
                case 53: case 67: return L.T("Tip: server or share not found. Check the name and the network.");
                case 59: case 64: case 121: return L.T("Tip: the network connection was interrupted. Restartable mode (/Z) helps with unstable connections.");
                case 112: return L.T("Tip: the target drive is full.");
                case 1314: return L.T("Tip: this requires administrator rights.");
            }
            return "";
        }
    }
}
