using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using System.Windows.Threading;

namespace RigTune.Ui
{
    // The confirm, progress and result dialog, and the work it runs.
    partial class MainModel
    {
        /// <summary>The window moves the keyboard focus when this fires.</summary>
        public event Action DialogChanged = delegate { };

        bool dialogOpen, dialogBusy, dialogDanger, closeWhenDone;
        double progress;
        Action onYes, onExtra, onClosed;
        CancellationTokenSource running;

        public bool DialogOpen { get { return dialogOpen; } }
        public bool DialogBusy { get { return dialogBusy; } }
        public string DialogTitle { get; private set; }
        public string DialogText { get; private set; }
        public List<TextRow> DialogLines { get; private set; }
        public string DialogOkText { get; private set; }
        public string DialogCancelText { get; private set; }
        public string DialogExtraText { get; private set; }
        public bool DialogHasOk { get { return DialogOkText != null && !dialogDanger; } }
        public bool DialogHasDanger { get { return DialogOkText != null && dialogDanger; } }
        public bool DialogHasExtra { get { return DialogExtraText != null; } }
        public double DialogProgress { get { return progress; } private set { Set(ref progress, value); } }
        public ICommand DialogYes { get; private set; }
        public ICommand DialogNo { get; private set; }
        public ICommand DialogExtra { get; private set; }

        void Ask(string title, string text, List<TextRow> lines, string ok, bool danger, Action yes)
        {
            Ask(title, text, lines, ok, danger, yes, null, null);
        }

        void Ask(string title, string text, List<TextRow> lines, string ok, bool danger, Action yes, string extra, Action onExtraPressed)
        {
            DialogTitle = title;
            DialogText = text;
            DialogLines = lines ?? new List<TextRow>();
            DialogOkText = ok;
            DialogCancelText = ok == null ? "Close" : "Cancel";
            DialogExtraText = extra;
            dialogDanger = danger;
            onYes = yes;
            onExtra = onExtraPressed;
            onClosed = null;
            dialogBusy = false;
            dialogOpen = true;
            Raise("");
            DialogChanged();
        }

        void Close(Action then)
        {
            if (dialogBusy) return;
            dialogOpen = false;
            Raise("");
            DialogChanged();
            if (then != null) then();
        }

        void CancelDialog()
        {
            if (!dialogBusy) { Close(onClosed); return; }
            running.Cancel();
            DialogText = "Stopping…";
            Raise("DialogText");
        }

        /// <summary>False while files are being deleted: RigTune stops first, then closes by itself.</summary>
        public bool TryClose()
        {
            if (!dialogBusy) return true;
            closeWhenDone = true;
            CancelDialog();
            return false;
        }

        // ---------------------------------------------------------------- what to ask

        static string Lower(string title)
        {
            bool name = title.Length > 1 && char.IsUpper(title[1]) || title.StartsWith("Windows", StringComparison.Ordinal) || title.StartsWith("Recycle", StringComparison.Ordinal);
            return name ? title : char.ToLowerInvariant(title[0]) + title.Substring(1);
        }

        static TextRow Planned(CleanItem c) { return new TextRow { Kind = "Delete", Title = c.Title, Detail = c.Note, ActionText = Fmt.Bytes(c.Bytes) }; }
        static TextRow Planned(Tweak t) { return new TextRow { Kind = "Change", Title = t.Title, Detail = string.Join(" ", new[] { t.What, t.Cost, t.AlsoChanges() }.Where(s => !string.IsNullOrEmpty(s))) }; }

        public void AskOptimize()
        {
            if (!scanned || scanning || dialogOpen) return;
            List<CleanItem> clean = data.Clean.Where(c => c.Recommended && c.Bytes > 0).ToList();
            List<Tweak> tweaks = Catalog.All.Where(t => t.Suggested && Known.Unavailable(t) == null && !Known.IsOn(t)).ToList();
            if (clean.Count + tweaks.Count == 0)
            {
                Ask("Nothing to do", "Every setting RigTune recommends is already on, and there's nothing worth cleaning up.", null, null, false, null);
                return;
            }

            if (Env.PrivateCopy)
            {
                Ask("Reopen RigTune first", "Another app opened RigTune, so changes made here wouldn't reach Windows. Once it's reopened, it can do this:",
                    clean.Select(Planned).Concat(tweaks.Select(Planned)).ToList(), "Reopen normally", false, Reopen);
                return;
            }

            List<CleanItem> cleanNow = clean.Where(c => Env.Blocked(c.NeedsAdmin, !c.NeedsAdmin) == null).ToList();
            List<Tweak> tweaksNow = tweaks.Where(t => Known.WhyNot(t) == null).ToList();
            List<string> later = clean.Except(cleanNow).Select(c => c.Title).Concat(tweaks.Except(tweaksNow).Select(t => t.Title)).ToList();
            List<TextRow> lines = cleanNow.OrderByDescending(c => c.Bytes).Select(Planned).Concat(tweaksNow.Select(Planned)).ToList();
            if (later.Count > 0) lines.Add(new TextRow { Kind = "Admin", Title = Fmt.Count(later.Count, "more needs", "more need") + " administrator rights", Detail = string.Join(", ", later) + "." });

            bool canElevate = later.Count > 0 && !Env.IsAdmin;
            Action elevate = () => RestartElevated("optimize");
            if (cleanNow.Count + tweaksNow.Count == 0)
            {
                Ask("Administrator rights needed", "Everything that's left to do here needs them.", lines, canElevate ? "Restart as administrator" : null, false, elevate);
                return;
            }

            long bytes = cleanNow.Sum(c => c.Bytes);
            string settings = Fmt.Count(tweaksNow.Count, "setting", "settings");
            string text = cleanNow.Count == 0 ? "RigTune will change " + settings + ". You can undo this later."
                : tweaksNow.Count == 0 ? "RigTune will delete " + Fmt.Bytes(bytes) + " of leftover files. Deleted files can't be brought back."
                : "RigTune will delete " + Fmt.Bytes(bytes) + " of leftover files and change " + settings + ". You can undo the settings later, but not the deleted files.";
            if (later.Count > 0) text += " " + Fmt.Count(later.Count, "more step needs", "more steps need") + " administrator rights.";
            Ask("Optimize this PC?", text, lines, "Optimize", false, () => Run(cleanNow, tweaksNow, later), canElevate ? "Restart as administrator" : null, elevate);
        }

        void AskClean()
        {
            List<CleanItem> items = Ticked.Select(r => r.Item).OrderByDescending(i => i.Bytes).ToList();
            if (items.Count == 0) return;
            string text = "These files are deleted for good. They don't go to the Recycle Bin, and Undo can't bring them back.";
            if (items.Any(i => i.Id == "windowsold")) text += " Windows.old can hold old personal files, so look inside before you delete it.";
            Ask("Delete " + Fmt.Bytes(items.Sum(i => i.Bytes)) + "?", text, items.Select(Planned).ToList(), "Delete", true, () => Run(items, new List<Tweak>(), new List<string>()));
        }

        // ---------------------------------------------------------------- doing it

        void Run(List<CleanItem> clean, List<Tweak> tweaks, List<string> skipped)
        {
            Run(clean, tweaks.Select(t => new KeyValuePair<Tweak, bool>(t, true)).ToList(), skipped, false);
        }

        /// <summary>Makes the changes with progress, then shows what happened. A restore point, when asked for, comes first.</summary>
        async void Run(List<CleanItem> clean, List<KeyValuePair<Tweak, bool>> tweaks, List<string> skipped, bool restorePoint)
        {
            running = new CancellationTokenSource();
            CancellationToken stop = running.Token;
            DialogTitle = clean.Count == 0 ? "Changing settings…" : tweaks.Count > 0 ? "Optimizing…" : "Cleaning up…";
            DialogText = "";
            DialogLines = new List<TextRow>();
            DialogOkText = null;
            DialogExtraText = null;
            DialogCancelText = "Stop";
            progress = 0;
            dialogBusy = true;
            dialogOpen = true;
            Raise("");
            DialogChanged();

            long total = Math.Max(1, clean.Sum(c => c.Bytes)), before = 0, now = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += delegate { DialogProgress = Math.Min(1, (before + Interlocked.Read(ref now)) / (double)total); };
            timer.Start();

            var results = new List<TextRow>();
            long freed = 0;
            int changed = 0;
            string after = null;

            if (restorePoint)
            {
                Step("Asking Windows for a restore point…");
                string refused = await System.Threading.Tasks.Task.Run(() => Sys.CreateRestorePoint("Before RigTune changed settings"));
                if (refused != null)
                {
                    results.Add(new TextRow(Level.Bad, "No restore point", refused + " Nothing was changed."));
                    tweaks = new List<KeyValuePair<Tweak, bool>>();
                    clean = new List<CleanItem>();
                }
                else results.Add(new TextRow(Level.Good, "Restore point made", "Windows keeps one a day: if you made one in the last 24 hours, that one stays instead."));
            }

            foreach (KeyValuePair<Tweak, bool> change in tweaks)
            {
                if (stop.IsCancellationRequested) break;
                Tweak t = change.Key;
                Step(t.Title);
                string error = await Attempt(() => TweakEngine.Set(t, change.Value));
                if (error != null) { results.Add(new TextRow(Level.Bad, t.Title, error)); continue; }
                changed++;
                if (t.After != null)
                {
                    if (!waiting.Remove(t.Id)) waiting.Add(t.Id); // switching it back leaves nothing to finish
                    if (after != "restart") after = t.After;
                }
                results.Add(new TextRow(Level.Good, change.Value ? t.Done : "Turned off: " + t.Title, ""));
            }

            foreach (CleanItem c in clean)
            {
                if (stop.IsCancellationRequested) break;
                Step("Deleting " + Lower(c.Title));
                CleanOutcome o = null;
                string error = await Attempt(() => o = Cleaner.Clean(c, stop, b => Interlocked.Exchange(ref now, b)));
                before += c.Bytes;
                Interlocked.Exchange(ref now, 0);
                if (error != null) { results.Add(new TextRow(Level.Bad, c.Title, error)); continue; }
                freed += o.Freed;
                results.Add(Result(c, o));
            }
            timer.Stop();

            if (skipped.Count > 0) results.Add(new TextRow { Kind = "Admin", Title = "Skipped, because they need administrator rights", Detail = string.Join(", ", skipped) + "." });
            string settings = Fmt.Count(changed, "setting", "settings");
            DialogTitle = freed > 0 && changed > 0 ? "Freed " + Fmt.Bytes(freed) + " and changed " + settings
                : freed > 0 ? "Freed " + Fmt.Bytes(freed)
                : changed > 0 ? "Changed " + settings
                : "Nothing was changed";
            var notes = new List<string>();
            if (stop.IsCancellationRequested) notes.Add("You stopped it partway.");
            if (after != null) notes.Add(after == "restart" ? "Restart Windows to finish." : "Sign out and back in to finish.");
            if (changed > 0) notes.Add("The Undo page can put the settings back.");
            DialogText = string.Join(" ", notes);
            DialogLines = results;
            DialogCancelText = "Done";
            dialogBusy = false;
            onClosed = () => { System.Threading.Tasks.Task ignored = ScanAsync(); };
            RefreshUndo();
            Raise("");
            DialogChanged();
            if (closeWhenDone) CloseRequested();
        }

        void Step(string text) { DialogText = text; Raise("DialogText"); }

        static TextRow Result(CleanItem c, CleanOutcome o)
        {
            var notes = new List<string>();
            if (o.InUse > 0) notes.Add(Fmt.Count(o.InUse, "file is", "files are") + " in use and stayed.");
            if (o.Denied > 0) notes.Add(Fmt.Count(o.Denied, "item", "items") + (Env.IsAdmin ? " couldn't be deleted." : " couldn't be deleted without administrator rights."));
            Level level = o.Freed > 0 ? Level.Good : Level.Info;
            return new TextRow(level, c.Title, string.Join(" ", notes)) { ActionText = Fmt.Bytes(o.Freed) };
        }
    }
}
