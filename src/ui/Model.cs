using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace RigTune.Ui
{
    /// <summary>
    /// Everything the window shows. State lives in plain fields; after a change, Raise("") makes the window
    /// read the properties again. This part covers navigation, scanning and the overview.
    /// </summary>
    partial class MainModel : Bindable
    {
        public event Action CloseRequested = delegate { };

        ScanData data = new ScanData();
        bool scanning, scanned, scanAgain, checkedCopy, optimizeWhenReady;
        string page = "overview";

        public MainModel()
        {
            Nav = new List<NavItem>
            {
                new NavItem { Id = "overview", Label = "Overview", Glyph = "" },
                new NavItem { Id = "clean", Label = "Clean up", Glyph = "" },
                new NavItem { Id = "startup", Label = "Startup apps", Glyph = "" },
                new NavItem { Id = "tweaks", Label = "Tweaks", Glyph = "" },
                new NavItem { Id = "boost", Label = "Live boost", Glyph = "" },
                new NavItem { Id = "space", Label = "Disk space", Glyph = "" },
                new NavItem { Id = "security", Label = "Security check", Glyph = "" },
                new NavItem { Id = "undo", Label = "Undo", Glyph = "" },
                new NavItem { Id = "settings", Label = "Settings", Glyph = "\uE713" }
            };
            Findings = new List<TextRow>();
            CleanSafe = new List<CleanRow>();
            CleanOther = new List<CleanRow>();
            StartupRows = new List<SwitchRow>();
            TweakGroups = new List<TweakGroup>();
            SecurityRows = new List<TextRow>();
            UndoRows = new List<TextRow>();
            SpaceTargets = new List<TextRow>();
            SpaceRows = new List<SpaceRow>();
            Crumbs = new List<TextRow>();
            DialogLines = new List<TextRow>();
            DialogTitle = DialogText = "";
            InitBoost();
            InitSettings();
            InitTools();

            Elevate = new Command(() => RestartElevated(page));
            BannerAction = new Command(Reopen);
            Dismiss = new Command(() => { Message = null; Raise(""); });
            Rescan = new Command(() => { Task ignored = ScanAsync(); });
            Optimize = new Command(AskOptimize);
            SaveReport = new Command(Save);
            CleanNow = new Command(AskClean);
            UndoAll = new Command(AskUndoAll);
            OpenLog = new Command(() => Shell.Open(Log.FilePath));
            SpaceMode = new Command(SwitchSpaceMode);
            DialogYes = new Command(() => Close(onYes));
            DialogNo = new Command(CancelDialog);
            DialogExtra = new Command(() => Close(onExtra));
            Shell.Failed = text => Say(Level.Bad, text);
        }

        /// <summary>Opens a page and starts the first scan. "optimize" asks what to do as soon as the scan is in.</summary>
        public Task Start(string first)
        {
            optimizeWhenReady = first == "optimize";
            if (Nav.Any(n => n.Id == first)) Page = first;
            return ScanAsync();
        }

        // ---------------------------------------------------------------- navigation and messages

        public List<NavItem> Nav { get; private set; }

        public string Page
        {
            get { return page; }
            set
            {
                if (value == null || value == page) return;
                page = value;
                if (page == "overview" && scanned) BuildOverview(); // a switch on another page may have changed it
                if (page == "boost") RefreshBoostData();
                if (page == "undo") RefreshUndo();
                if (page == "clean") RefreshBusyApps();
                Raise("");
            }
        }

        public bool OnOverview { get { return page == "overview"; } }
        public bool OnClean { get { return page == "clean"; } }
        public bool OnStartup { get { return page == "startup"; } }
        public bool OnTweaks { get { return page == "tweaks"; } }
        public bool OnBoost { get { return page == "boost"; } }
        public bool OnSpace { get { return page == "space"; } }
        public bool OnSecurity { get { return page == "security"; } }
        public bool OnUndo { get { return page == "undo"; } }

        public string RightsText { get { return Env.IsAdmin ? "Running as administrator" : "Some changes need administrator rights."; } }
        public bool CanElevate { get { return !Env.IsAdmin; } }
        public ICommand Elevate { get; private set; }

        public string Banner
        {
            get
            {
                if (Env.PrivateCopy) return "Another app opened RigTune and gave it a private copy of your settings. Changes made here wouldn't reach Windows.";
                if (Env.OtherUser) return "This administrator is a different Windows account, so your own settings and files are locked here. Open RigTune normally to change those.";
                return null;
            }
        }
        public bool HasBanner { get { return Banner != null; } }
        public string BannerButton { get { return Env.PrivateCopy ? "Reopen normally" : null; } }
        public ICommand BannerAction { get; private set; }

        public string Message { get; private set; }
        public bool HasMessage { get { return Message != null; } }
        public TextRow MessageIcon { get; private set; }
        public ICommand Dismiss { get; private set; }

        void Say(Level level, string text)
        {
            Message = text;
            MessageIcon = new TextRow(level, "", "");
            Raise("");
        }

        public void Crashed(Exception ex) { Say(Level.Bad, "Something went wrong: " + ex.Message + " The log on the Undo page has the details."); }

        void RestartElevated(string then)
        {
            if (Shell.Elevate(then)) CloseRequested();
        }

        void Reopen()
        {
            if (Shell.ReopenNormally(page)) CloseRequested();
            else Say(Level.Warn, "Windows didn't reopen RigTune. Close it, then open RigTune.exe from File Explorer.");
        }

        /// <summary>Makes a change in the background and returns what went wrong in plain words, or null.</summary>
        async Task<string> Attempt(Action work)
        {
            if (scanning) scanAgain = true; // what that scan has read so far may be out of date now
            try { await Task.Run(work); return null; }
            catch (TweakException ex) { return ex.Message; }
            catch (Exception ex)
            {
                Log.Write("Unexpected: " + ex);
                return "That didn't work: " + ex.Message;
            }
        }

        // ---------------------------------------------------------------- scanning

        public ICommand Rescan { get; private set; }
        public bool NotScanning { get { return !scanning; } }

        public async Task ScanAsync()
        {
            if (scanning) { scanAgain = true; return; }
            scanning = true;
            scanAgain = false;
            Raise("");

            var s = new ScanData();
            var failed = new List<string>();
            if (!checkedCopy)
            {
                await Part(failed, "where RigTune was opened from", () => Env.PrivateCopy = Sys.RunsInPrivateCopy());
                checkedCopy = true;
                Raise("");
            }

            CancellationToken none = CancellationToken.None;
            Task facts = Task.WhenAll(Part(failed, "hardware", () => Scan.Facts(s)), Part(failed, "drives and memory", () => Scan.Usage(s)));
            Task rest = Task.WhenAll(
                Part(failed, "files to clean", () => Scan.Cleanable(s, none)),
                Part(failed, "Downloads", () => Scan.Downloads(s, none)),
                Part(failed, "startup apps", () => Scan.StartupApps(s)),
                Part(failed, "security", () => Scan.Security(s)),
                Part(failed, "settings", Known.ReadAll));

            await facts;
            if (!scanned) { data = s; BuildSpaceTargets(); Raise(""); } // show the PC while the slower parts run
            await rest;

            var busy = new HashSet<string>();
            await Part(failed, "open apps", () => busy = BusyApps(s.Clean));

            data = s;
            scanned = true;
            scanning = false;
            BuildOverview();
            BuildClean(busy);
            BuildStartup();
            BuildTweaks();
            BuildSecurity();
            BuildSpaceTargets();
            RefreshBoostData();
            RefreshUndo();
            if (failed.Count > 0) Say(Level.Warn, "RigTune couldn't check " + string.Join(", ", failed) + ". The log has the details.");
            Raise("");

            if (scanAgain) { await ScanAsync(); return; }
            if (optimizeWhenReady) { optimizeWhenReady = false; AskOptimize(); }
        }

        /// <summary>One piece of the scan. If it fails, the rest still shows and the person is told what's missing.</summary>
        static async Task Part(List<string> failed, string name, Action work)
        {
            try { await Task.Run(work); }
            catch (Exception ex)
            {
                Log.Write("Scan failed for " + name + ": " + ex);
                lock (failed) failed.Add(name);
            }
        }

        // ---------------------------------------------------------------- overview

        public string Model { get { return data.Model.Length > 0 ? data.Model : "This PC"; } }
        public string Specs
        {
            get
            {
                if (data.Processor.Length == 0) return "Reading this PC…";
                var parts = new List<string> { data.Processor };
                string gpu = data.Graphics.FirstOrDefault(g => g.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 || g.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0) ?? data.Graphics.FirstOrDefault();
                if (gpu != null) parts.Add(gpu.Replace("NVIDIA GeForce ", "").Replace(" Laptop GPU", " Laptop"));
                parts.Add(Math.Round(data.Memory.TotalPhys / 1073741824.0) + " GB memory");
                string[] w = data.Windows.Split('(')[0].Trim().Split(' ');
                parts.Add(string.Join(" ", w.Take(2).Concat(w.Skip(2).Reverse().Take(1)))); // "Windows 11 25H2"; the report has the full name
                return string.Join("  ·  ", parts);
            }
        }

        static GridLength Star(double v) { return new GridLength(Math.Max(v, 0), GridUnitType.Star); }

        long Cleanable { get { return scanned ? data.Cleanable : 0; } }
        public string DriveName { get { return data.SystemDrive == null ? "Drive" : "Drive " + data.SystemDrive.Root.TrimEnd('\\'); } }
        public string DriveFree { get { return data.SystemDrive == null ? "" : Fmt.Bytes(data.SystemDrive.Free) + " free of " + Fmt.Bytes(data.SystemDrive.Total); } }
        public GridLength UsedPart { get { return Star(data.SystemDrive == null ? 1 : data.SystemDrive.Total - data.SystemDrive.Free - Cleanable); } }
        public GridLength CleanPart { get { return Star(Cleanable); } }
        public GridLength FreePart { get { return Star(data.SystemDrive == null ? 0 : data.SystemDrive.Free); } }
        public string UsedText { get { return data.SystemDrive == null ? "In use" : "In use, " + Fmt.Bytes(data.SystemDrive.Total - data.SystemDrive.Free - Cleanable); } }
        public string CleanText { get { return scanned ? "Can be cleaned, " + Fmt.Bytes(Cleanable) : "Checking what can be cleaned…"; } }

        public string MemoryText { get { return data.Memory.TotalPhys == 0 ? "" : data.Memory.Load + "% of " + Fmt.Bytes((long)data.Memory.TotalPhys) + " in use"; } }
        public GridLength MemoryUsedPart { get { return Star(data.Memory.Load); } }
        public GridLength MemoryFreePart { get { return Star(100 - data.Memory.Load); } }
        public string MemoryTop { get { return data.TopMemory.Count == 0 ? "" : "Using the most: " + string.Join(", ", data.TopMemory.Take(4).Select(m => m.Name + " " + Fmt.Bytes(m.Bytes))); } }

        public List<TextRow> Findings { get; private set; }
        public bool HasFindings { get { return Findings.Count > 0; } }
        public string FindingsTitle { get { return !scanned ? "Checking this PC…" : HasFindings ? "Needs attention" : "Nothing needs attention"; } }
        public string GoodText { get; private set; }
        public bool HasGood { get { return !string.IsNullOrEmpty(GoodText); } }

        void BuildOverview()
        {
            CountRing();
            Findings = RigTune.Findings.From(data).Select(FindingRow).ToList();
            GoodText = string.Join("   ·   ", RigTune.Findings.AlreadyGood(data));
        }

        TextRow FindingRow(Finding f)
        {
            var row = new TextRow(f.Level, f.Title, f.Detail) { ActionText = f.ActionText };
            if (f.Target != null) row.Action = new Command(() => Shell.Open(f.Target));
            else if (f.Folder != null) row.Action = new Command(() => { Page = "space"; ScanSpace(f.Folder); });
            else if (f.Page != null) row.Action = new Command(() => Page = f.Page);
            return row;
        }

        public ICommand Optimize { get; private set; }
        public ICommand SaveReport { get; private set; }

        void Save()
        {
            string path = Shell.PickSave("RigTune report " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".txt", "Text file|*.txt");
            if (path == null) return;
            try { File.WriteAllText(path, Scan.Report(data), new UTF8Encoding(true)); Say(Level.Good, "Report saved."); }
            catch (IOException ex) { Say(Level.Bad, "The report wasn't saved: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Say(Level.Bad, "The report wasn't saved: " + ex.Message); }
        }
    }
}
