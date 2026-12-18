using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace RigTune.Ui
{
    /// <summary>One app on the Live boost page. Kept between refreshes and updated in place, so the list doesn't flicker.</summary>
    class BoostProcessRow : Bindable
    {
        string title, detail, size, action, kind;
        bool frozen;
        ICommand act, trim;

        public string Name { get; set; }
        public int[] Pids { get; set; }
        public long Bytes { get; set; }
        public string Title { get { return title; } set { Set(ref title, value); } }
        public string Detail { get { return detail; } set { Set(ref detail, value); } }
        public string SizeText { get { return size; } set { Set(ref size, value); } }
        public string ActionText { get { return action; } set { Set(ref action, value); } }
        public string Kind { get { return kind; } set { Set(ref kind, value); } }
        public bool IsFrozen { get { return frozen; } set { Set(ref frozen, value); } }
        public bool CanAct { get; set; }
        public ICommand Action { get { return act; } set { Set(ref act, value); } }
        public ICommand Trim { get { return trim; } set { Set(ref trim, value); } }
        public string TrimName { get { return "Trim " + Name; } }
    }

    /// <summary>What a Live boost refresh reads, taken off the window's thread.</summary>
    class BoostReading
    {
        public double TimerMs;
        public long Standby;
        public Native.MemoryStatus Memory;
        public List<ProcessGroup> Processes;
    }

    // Live Boost page: 0.5 ms timer lock, standby memory purge/watchdog and reversible app freezer.
    // Zero permanent Windows settings are changed here, and Closing resumes/releases everything.
    partial class MainModel
    {
        static readonly HashSet<string> FreezeTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "brave", "chrome", "msedge", "msedgewebview2", "opera", "vivaldi", "firefox",
            "Discord", "Spotify", "Steam", "steamwebhelper", "RiotClientServices",
            "Teams", "ms-teams", "WhatsApp.Root", "Telegram", "wallpaper64", "wallpaper32"
        };

        readonly HashSet<int> frozenPids = new HashSet<int>();
        bool timerLocked, autoPurgeWatchdog;
        double timerMs = 15.625;
        long standbyBytes, ramTotalBytes, ramFreeBytes, commitLimitBytes, commitFreeBytes;
        DispatcherTimer boostLoop;
        DateTime lastAutoPurge = DateTime.MinValue;

        public List<BoostProcessRow> BoostProcesses { get; private set; }
        public bool HasBoostProcesses { get { return BoostProcesses != null && BoostProcesses.Count > 0; } }
        public bool NoBoostProcesses { get { return !HasBoostProcesses; } }

        public bool TimerLocked
        {
            get { return timerLocked; }
            set
            {
                if (value == timerLocked) return;
                double actual = Sys.SetTimerResolution(value);
                timerLocked = value;
                timerMs = actual;
                Raise("TimerLocked");
                Raise("TimerText");
                Raise("TimerBadge");
                Say(Level.Good, value
                    ? "System timer locked at " + actual.ToString("0.###") + " ms while RigTune is open."
                    : "System timer released back to Windows default (" + actual.ToString("0.###") + " ms).");
            }
        }

        public string TimerText { get { return timerMs.ToString("0.###") + " ms resolution"; } }
        public string TimerBadge { get { return timerLocked ? "Active lock" : "Default"; } }

        public bool AutoPurgeWatchdog
        {
            get { return autoPurgeWatchdog; }
            set
            {
                if (value == autoPurgeWatchdog) return;
                if (value && Env.Blocked(true, false) != null)
                {
                    Say(Level.Info, "Auto-purge needs administrator rights.");
                    Raise("AutoPurgeWatchdog");
                    return;
                }
                autoPurgeWatchdog = value;
                Raise("AutoPurgeWatchdog");
                Say(Level.Info, value ? "Standby RAM auto-purge is watching free memory (< 1.5 GB)." : "Standby RAM auto-purge is off.");
            }
        }

        public bool CanPurgeStandby { get { return Env.Blocked(true, false) == null; } }
        public string StandbyText { get { return Fmt.Bytes(standbyBytes) + " standby cache"; } }
        public string BoostRamText
        {
            get
            {
                return ramTotalBytes == 0
                    ? "Reading memory…"
                    : Fmt.Bytes(ramFreeBytes) + " free of " + Fmt.Bytes(ramTotalBytes) + "  ·  " + Fmt.Bytes(commitFreeBytes) + " / " + Fmt.Bytes(commitLimitBytes) + " commit free";
            }
        }
        public GridLength BoostUsedPart { get { return Star(Math.Max(0, ramTotalBytes - ramFreeBytes)); } }
        public GridLength BoostFreePart { get { return Star(Math.Max(1, ramFreeBytes)); } }
        public string FrozenSummary
        {
            get
            {
                int n = BoostProcesses == null ? 0 : BoostProcesses.Count(p => p.IsFrozen);
                return n == 0
                    ? "No background apps paused"
                    : Fmt.Count(n, "app is", "apps are") + " paused at 0% CPU — auto-resumes when RigTune closes";
            }
        }
        public bool HasFrozenApps { get { return frozenPids.Count > 0; } }

        public ICommand PurgeStandby { get; private set; }
        public ICommand FreezeHogs { get; private set; }
        public ICommand ResumeAllBoost { get; private set; }
        public ICommand RefreshBoostCmd { get; private set; }
        public ICommand TrimAll { get; private set; }
        bool boostReading;

        /// <summary>True while a Live boost refresh is still reading in the background.</summary>
        internal bool IsBoostReading { get { return boostReading; } }

        void InitBoost()
        {
            BoostProcesses = new List<BoostProcessRow>();
            PurgeStandby = new Command(RunPurgeStandby);
            FreezeHogs = new Command(RunFreezeHogs);
            ResumeAllBoost = new Command(delegate { int count = ResumeAllFrozen(); RefreshBoostData(); Say(Level.Good, count > 0 ? "Resumed " + Fmt.Count(count, "process", "processes") + "." : "Nothing was paused."); });
            RefreshBoostCmd = new Command(RefreshBoostData);
            TrimAll = new Command(RunTrimAll);
        }

        public void StartBoostLoop(Dispatcher dispatcher)
        {
            if (boostLoop != null) return;
            boostLoop = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2.5) };
            boostLoop.Tick += delegate
            {
                if (autoPurgeWatchdog && Env.IsAdmin && !Env.PrivateCopy)
                {
                    Native.MemoryStatus m = Sys.MemoryStatus();
                    if (m.TotalPhys > 0 && m.AvailPhys < (1536UL << 20) && (DateTime.UtcNow - lastAutoPurge).TotalSeconds > 20)
                    {
                        lastAutoPurge = DateTime.UtcNow;
                        try
                        {
                            long freed = Sys.PurgeStandby();
                            if (page == "boost") Say(Level.Good, "Auto-purge cleared " + Fmt.Bytes(freed) + " from standby cache.");
                        }
                        catch (TweakException) { }
                    }
                }
                if (page == "boost" && !boostReading) RefreshBoostInBackground();
            };
            boostLoop.Start();
        }

        void RunPurgeStandby()
        {
            try
            {
                long freed = Sys.PurgeStandby();
                RefreshBoostData();
                Say(Level.Good, freed > 0 ? "Cleared " + Fmt.Bytes(freed) + " of standby cache." : "Standby memory list purged.");
            }
            catch (TweakException ex) { Say(Level.Warn, ex.Message); }
        }

        static BoostReading ReadBoost()
        {
            return new BoostReading { TimerMs = Sys.TimerResolutionMs(), Standby = Sys.StandbyBytes(), Memory = Sys.MemoryStatus(), Processes = Sys.RunningProcesses() };
        }

        public void RefreshBoostData() { ShowBoost(ReadBoost()); }

        /// <summary>The timer's refresh: reading every process can take a moment, so it happens off the window's thread.</summary>
        async void RefreshBoostInBackground()
        {
            boostReading = true;
            try
            {
                BoostReading r = await System.Threading.Tasks.Task.Run(() => ReadBoost());
                if (boostLoop != null) ShowBoost(r); // the window may have closed meanwhile
            }
            catch (Exception ex) { Log.Write("Live boost refresh failed: " + ex.Message); }
            finally { boostReading = false; }
        }

        void ShowBoost(BoostReading r)
        {
            timerMs = r.TimerMs;
            standbyBytes = r.Standby;
            ramTotalBytes = (long)r.Memory.TotalPhys;
            ramFreeBytes = (long)r.Memory.AvailPhys;
            commitLimitBytes = (long)r.Memory.TotalPage;
            commitFreeBytes = (long)r.Memory.AvailPage;

            List<ProcessGroup> top = r.Processes.Where(p => !p.Protected && p.Bytes >= (15L << 20)).OrderByDescending(p => p.Bytes).Take(16).ToList();
            bool sameApps = BoostProcesses.Count == top.Count && BoostProcesses.Select(b => b.Name).SequenceEqual(top.Select(g => g.Name), StringComparer.OrdinalIgnoreCase);
            List<BoostProcessRow> rows = sameApps ? BoostProcesses : top.Select(g => new BoostProcessRow { Name = g.Name, CanAct = true }).ToList();
            for (int i = 0; i < top.Count; i++) Fill(rows[i], top[i]);
            BoostProcesses = rows;
            foreach (string p in new[] { "TimerText", "TimerBadge", "StandbyText", "BoostRamText", "BoostUsedPart", "BoostFreePart", "CanPurgeStandby", "HasBoostProcesses", "NoBoostProcesses", "FrozenSummary", "HasFrozenApps" })
                Raise(p);
            if (!sameApps) Raise("BoostProcesses");
        }

        void Fill(BoostProcessRow row, ProcessGroup g)
        {
            bool frozen = g.Pids.Any(id => frozenPids.Contains(id));
            row.Pids = g.Pids;
            row.Bytes = g.Bytes;
            row.IsFrozen = frozen;
            row.Kind = frozen ? "Warn" : "Info";
            row.Title = g.Name + (g.Pids.Length > 1 ? "  (" + g.Pids.Length + ")" : "");
            row.Detail = frozen ? "Paused at 0% CPU and trimmed" : "Running in the background";
            row.SizeText = Fmt.Bytes(g.Bytes);
            row.ActionText = frozen ? "Resume" : "Pause + trim";
            row.Action = new Command(() => ToggleFreezeGroup(g, !frozen));
            row.Trim = new Command(() => TrimGroup(row));
        }

        /// <summary>Moves an app's idle memory out of RAM without pausing it.</summary>
        void TrimGroup(BoostProcessRow row)
        {
            int done = row.Pids.Count(Sys.TrimProcess);
            RefreshBoostData();
            if (done == 0) Say(Level.Warn, "Windows didn't let RigTune trim " + row.Name + ".");
            else Say(Level.Good, "Moved " + row.Name + "'s idle memory out of RAM. It keeps running and takes back what it needs.");
        }

        void RunTrimAll()
        {
            int apps = 0;
            foreach (BoostProcessRow r in BoostProcesses.ToList())
                if (r.Pids.Count(Sys.TrimProcess) > 0) apps++;
            RefreshBoostData();
            Say(apps > 0 ? Level.Good : Level.Warn, apps > 0
                ? "Moved the idle memory of " + Fmt.Count(apps, "app", "apps") + " out of RAM. They keep running and take back what they need."
                : "Windows didn't let RigTune trim these apps.");
        }

        void ToggleFreezeGroup(ProcessGroup g, bool freeze)
        {
            int changed = 0;
            foreach (int pid in g.Pids)
            {
                if (Sys.FreezeProcess(pid, freeze))
                {
                    if (freeze) frozenPids.Add(pid);
                    else frozenPids.Remove(pid);
                    changed++;
                }
            }
            RefreshBoostData();
            if (changed == 0) Say(Level.Warn, "Windows didn't let RigTune " + (freeze ? "pause " : "resume ") + g.Name + ".");
            else Say(Level.Good, freeze ? "Paused " + g.Name + " (auto-resumes on exit)." : "Resumed " + g.Name + ".");
        }

        void RunFreezeHogs()
        {
            int count = 0;
            foreach (BoostProcessRow r in BoostProcesses.Where(p => !p.IsFrozen && FreezeTargets.Contains(p.Name)))
            {
                foreach (int pid in r.Pids)
                {
                    if (Sys.FreezeProcess(pid, true)) { frozenPids.Add(pid); count++; }
                }
            }
            RefreshBoostData();
            Say(count > 0 ? Level.Good : Level.Info, count > 0 ? "Paused " + Fmt.Count(count, "background process", "background processes") + "." : "None of the usual background hogs are running right now.");
        }

        public int ResumeAllFrozen()
        {
            int count = 0;
            foreach (int pid in frozenPids.ToList())
            {
                if (Sys.FreezeProcess(pid, false)) count++;
                frozenPids.Remove(pid);
            }
            return count;
        }

        public void CleanupLiveBoost()
        {
            if (boostLoop != null) { boostLoop.Stop(); boostLoop = null; }
            ResumeAllFrozen();
            if (timerLocked)
            {
                Sys.SetTimerResolution(false);
                timerLocked = false;
            }
        }
    }
}
