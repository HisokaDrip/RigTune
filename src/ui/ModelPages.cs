using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace RigTune.Ui
{
    // Clean up, Startup apps, Tweaks, Security check and Undo.
    partial class MainModel
    {
        // ---------------------------------------------------------------- clean up

        public List<CleanRow> CleanSafe { get; private set; }
        public List<CleanRow> CleanOther { get; private set; }
        public ICommand CleanNow { get; private set; }

        IEnumerable<CleanRow> Ticked { get { return CleanSafe.Concat(CleanOther).Where(r => r.IsChecked); } }
        public bool CanClean { get { return !scanning && Ticked.Any(); } }
        public bool HasCleanSafe { get { return CleanSafe.Count > 0; } }
        public bool HasCleanOther { get { return CleanOther.Count > 0; } }
        public string CleanSummary
        {
            get
            {
                if (!scanned) return "Measuring…";
                int n = Ticked.Count();
                return n == 0 ? "Nothing ticked" : Fmt.Count(n, "item", "items") + " ticked, " + Fmt.Bytes(Ticked.Sum(r => r.Item.Bytes));
            }
        }

        void BuildClean(HashSet<string> busy)
        {
            List<CleanRow> rows = data.Clean.Where(c => c.Bytes > 0 || c.Unreadable)
                .Select(c => new CleanRow(c, c.BusyProcess != null && busy.Contains(c.BusyProcess), CleanChanged)).ToList();
            CleanSafe = rows.Where(r => r.Item.Recommended).ToList();
            CleanOther = rows.Where(r => !r.Item.Recommended).ToList();
        }

        void CleanChanged() { Raise("CleanSummary"); Raise("CanClean"); }

        static HashSet<string> BusyApps(List<CleanItem> items)
        {
            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (items.All(i => i.BusyProcess == null)) return running;
            foreach (Process p in Process.GetProcesses()) using (p) running.Add(p.ProcessName);
            return running;
        }

        /// <summary>Browsers get opened and closed while RigTune is open, so look again when the page or window comes back.</summary>
        public async void RefreshBusyApps()
        {
            if (!scanned || scanning) return;
            List<CleanRow> rows = CleanSafe.Concat(CleanOther).Where(r => r.Item.BusyProcess != null).ToList();
            if (rows.Count == 0) return;
            HashSet<string> busy = await Task.Run(() => BusyApps(data.Clean));
            foreach (CleanRow r in rows) r.Busy = busy.Contains(r.Item.BusyProcess);
        }

        // ---------------------------------------------------------------- startup apps

        public List<SwitchRow> StartupRows { get; private set; }
        public string StartupNote
        {
            get
            {
                if (!scanned) return "Looking for apps that start when you sign in…";
                int on = data.Startup.Count(i => i.Enabled && !i.Missing);
                return Fmt.Count(on, "app starts", "apps start") + " when you sign in. Switching one off doesn't uninstall it. You can still open it yourself.";
            }
        }

        void BuildStartup() { StartupRows = data.Startup.Select(StartupRow).ToList(); }

        SwitchRow StartupRow(StartupItem item)
        {
            var row = new SwitchRow { Title = item.Name, Note = string.IsNullOrEmpty(item.Publisher) ? item.Source : item.Publisher + "  ·  " + item.Source };
            if (item.Missing) row.Cost = "The program is gone from this PC, so this entry does nothing.";
            else if (item.Unsigned) row.Cost = "No digital signature. That's common for small apps, but check that you know this one.";
            string why = item.Locked ? "Set by a policy" : Env.Blocked(item.NeedsAdmin, !item.NeedsAdmin);
            row.Show(item.Enabled);
            row.CanToggle = why == null;
            row.Status = Env.PrivateCopy ? "" : why ?? "";
            row.Flip = async on =>
            {
                string error = await Attempt(() => StartupList.Set(item, on));
                row.Show(item.Enabled);
                if (error != null) Say(Level.Bad, error);
                RefreshUndo();
                Raise("StartupNote");
            };
            return row;
        }

        // ---------------------------------------------------------------- tweaks

        readonly HashSet<string> waiting = new HashSet<string>(); // changed here and not finished until a restart or sign-out

        public List<TweakGroup> TweakGroups { get; private set; }

        void BuildTweaks()
        {
            tweakRows.Clear();
            TweakGroups = new[] { Catalog.Games, Catalog.Speed, Catalog.Network, Catalog.Background, Catalog.Storage }
                .Select(g => new TweakGroup { Name = g, Rows = Catalog.All.Where(t => t.Group == g).Select(TweakRow).ToList() }).ToList();
        }

        readonly Dictionary<string, SwitchRow> tweakRows = new Dictionary<string, SwitchRow>();

        SwitchRow TweakRow(Tweak t)
        {
            var row = new SwitchRow { Title = t.Title, Note = t.What, Cost = t.Cost.Length > 0 ? "Trade-off: " + t.Cost : "" };
            row.Flip = async on =>
            {
                if (on && t.Weakens && !Known.IsOn(t)) { AskWeaken(t, row); return; }
                string also = on ? t.AlsoChanges() : null;
                string error = await Attempt(() => TweakEngine.Set(t, on));
                if (error != null) Say(Level.Bad, error);
                else
                {
                    if (t.After != null && !waiting.Remove(t.Id)) waiting.Add(t.Id); // flipping it back leaves nothing to finish
                    if (also != null) Say(Level.Info, "The plugged-in power mode is now Balanced, because the one before overrides this setting. Undo puts it back.");
                }
                ReadTweak(t, row);
                foreach (Tweak other in TweakEngine.Linked(t).Where(o => o != t))
                {
                    SwitchRow linked;
                    if (tweakRows.TryGetValue(other.Id, out linked)) ReadTweak(other, linked);
                }
                RefreshUndo();
            };
            tweakRows[t.Id] = row;
            ReadTweak(t, row);
            return row;
        }

        void ReadTweak(Tweak t, SwitchRow row)
        {
            string why = Known.WhyNot(t), held = Known.HeldBack(t);
            bool on = Known.IsOn(t);
            row.Show(on);
            row.CanToggle = why == null;
            if (why != null) row.Status = Env.PrivateCopy && Known.Unavailable(t) == null ? "" : held != null ? held + " · " + why : why;
            else if (t.WaitsForRestart() || (waiting.Contains(t.Id) && t.After == "restart")) row.Status = "Restart Windows to finish";
            else if (waiting.Contains(t.Id)) row.Status = "Sign out to finish";
            else row.Status = held ?? (t.Suggested && !on ? "Recommended" : "");
        }

        // ---------------------------------------------------------------- security check

        public List<TextRow> SecurityRows { get; private set; }

        void BuildSecurity()
        {
            SecurityRows = data.Security.Select(SecurityRow).ToList();
            int issues = data.Security.Count(c => c.Level == Level.Bad || c.Level == Level.Warn);
            Nav.First(n => n.Id == "security").Badge = issues > 0 ? issues.ToString() : null;
        }

        TextRow SecurityRow(Check c)
        {
            var row = new TextRow(c.Level, c.Title, c.Detail);
            if (c.Fix == null)
            {
                row.ActionText = c.ActionText;
                if (c.ActionTarget != null) row.Action = new Command(() => Shell.Open(c.ActionTarget));
                return row;
            }

            Tweak fix = c.Fix;
            bool on = Known.IsOn(fix);
            row.ActionText = on ? "Undo" : fix.FixLabel;
            string blocked = Env.Blocked(fix.NeedsAdmin, fix.UserScope);
            if (Env.PrivateCopy || Env.OtherUser && blocked != null) { row.CanAct = false; row.Why = blocked; }
            else if (blocked != null)
                row.Action = new Command(() => Ask(fix.Title, "Changing this needs administrator rights. RigTune will restart and come back to this page.", null, "Restart as administrator", false, () => RestartElevated("security")));
            else if (on)
                row.Action = new Command(() => Ask("Undo “" + fix.Title + "”?", "This puts back the less safe setting that was there before.", null, "Undo", true, () => ChangeSecurity(fix, false)));
            else
                row.Action = new Command(() => Ask(fix.FixLabel + "?", fix.What + (fix.After == "restart" ? " Restart Windows afterwards to finish." : "") + " You can undo this later.", null, fix.FixLabel, false, () => ChangeSecurity(fix, true)));
            return row;
        }

        async void ChangeSecurity(Tweak fix, bool on)
        {
            string error = await Attempt(() => TweakEngine.Set(fix, on));
            data.Security = await Task.Run(() => SecurityScan.Refresh());
            BuildSecurity();
            RefreshUndo();
            if (error != null) Say(Level.Bad, error);
            else Say(Level.Good, on ? fix.Done + "." + (fix.After == "restart" ? " Restart Windows to finish." : "") : "“" + fix.Title + "” is back to how it was.");
        }

        // ---------------------------------------------------------------- undo

        public List<TextRow> UndoRows { get; private set; }
        public bool HasUndo { get { return UndoRows.Count > 0; } }
        public bool HasLog { get { return System.IO.File.Exists(Log.FilePath); } }
        public string UndoNote
        {
            get { return HasUndo ? "Every setting RigTune changed, and a button to put each one back. Deleted files can't be brought back." : "RigTune hasn't changed any settings. When it does, you can put them back here."; }
        }
        public ICommand UndoAll { get; private set; }
        public ICommand OpenLog { get; private set; }

        void RefreshUndo()
        {
            UndoRows = NewestFirst().Select(UndoRow).ToList();
            Nav.First(n => n.Id == "undo").Badge = HasUndo ? UndoRows.Count.ToString() : null;
            foreach (string p in new[] { "UndoRows", "HasUndo", "UndoNote", "HasLog" }) Raise(p);
        }

        // Also the order to undo them in: a later change may have been made inside a registry key that an earlier one created.
        static List<JournalEntry> NewestFirst()
        {
            List<JournalEntry> all = Journal.Load();
            all.Reverse();
            return all;
        }

        static string UndoBlocked(JournalEntry e)
        {
            Tweak t = Catalog.Find(e.Id);
            return t != null ? Env.Blocked(t.NeedsAdmin, t.UserScope) : Env.Blocked(e.NeedsAdmin, !e.NeedsAdmin);
        }

        TextRow UndoRow(JournalEntry e)
        {
            string why = UndoBlocked(e);
            return new TextRow(Level.Info, e.Title, (e.WasOn ? "Was on" : "Was off") + " before RigTune changed it " + Fmt.Ago(e.When) + " at " + e.When.ToString("t") + "." + (why == null ? "" : " " + why + "."))
            {
                ActionText = "Undo", CanAct = why == null, Why = why,
                Action = new Command(() => UndoEntries(new List<JournalEntry> { e }))
            };
        }

        void AskUndoAll()
        {
            List<JournalEntry> all = NewestFirst(), can = all.Where(e => UndoBlocked(e) == null).ToList();
            if (can.Count == 0) { Say(Level.Info, "These changes need administrator rights to undo."); return; }
            string left = can.Count < all.Count ? " " + Fmt.Count(all.Count - can.Count, "other change needs", "other changes need") + " administrator rights and will stay." : "";
            Ask("Undo everything?", "RigTune puts back the old value of " + Fmt.Count(can.Count, "setting", "settings") + "." + left,
                can.Select(e => new TextRow(Level.Info, e.Title, "Back to " + (e.WasOn ? "on" : "off"))).ToList(), "Undo everything", false, () => UndoEntries(can));
        }

        async void UndoEntries(List<JournalEntry> entries)
        {
            var errors = new List<string>();
            foreach (JournalEntry e in entries)
            {
                string error = await Attempt(() => TweakEngine.Undo(e));
                if (error != null) errors.Add(error);
                else if (Catalog.Find(e.Id) != null && Catalog.Find(e.Id).After != null) waiting.Add(e.Id);
            }
            RefreshUndo();
            BuildTweaks();
            if (errors.Count > 0) Say(Level.Bad, string.Join(" ", errors));
            else Say(Level.Good, entries.Count == 1 ? "“" + entries[0].Title + "” is back to how it was." : "Those settings are back to how they were.");
            await ScanAsync();
        }
    }
}
