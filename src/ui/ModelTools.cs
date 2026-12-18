using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;

namespace RigTune.Ui
{
    // Presets, search and saved settings on the Tweaks page; tools on the Undo page.
    partial class MainModel
    {
        public ICommand ApplyRecommended { get; private set; }
        public ICommand ApplyMaximum { get; private set; }
        public ICommand SaveSettings { get; private set; }
        public ICommand LoadSettings { get; private set; }
        public List<TextRow> ToolRows { get; private set; }

        void InitTools()
        {
            ApplyRecommended = new Command(() => AskPreset(Presets.Recommended));
            ApplyMaximum = new Command(() => AskPreset(Presets.Maximum));
            SaveSettings = new Command(SaveSettingsFile);
            LoadSettings = new Command(LoadSettingsFile);
            BuildTools();
        }

        // ---------------------------------------------------------------- search

        string tweakSearch = "";

        public string TweakSearch
        {
            get { return tweakSearch; }
            set
            {
                if (value == null || value == tweakSearch) return;
                tweakSearch = value;
                foreach (string p in new[] { "TweakSearch", "ShownTweakGroups", "NoTweakMatches", "NoTweakMatchesText" }) Raise(p);
            }
        }

        /// <summary>The groups with only the settings whose words match the search.</summary>
        public List<TweakGroup> ShownTweakGroups
        {
            get
            {
                string[] words = tweakSearch.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 0) return TweakGroups;
                Func<SwitchRow, bool> matches = r => words.All(w => (r.Title + " " + r.Note + " " + r.Cost).IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0);
                return TweakGroups.Select(g => new TweakGroup { Name = g.Name, Rows = g.Rows.Where(matches).ToList() }).Where(g => g.Rows.Count > 0).ToList();
            }
        }

        public bool NoTweakMatches { get { return tweakSearch.Trim().Length > 0 && ShownTweakGroups.Count == 0; } }
        public string NoTweakMatchesText { get { return "No setting mentions “" + tweakSearch.Trim() + "”."; } }

        // ---------------------------------------------------------------- presets

        void AskPreset(string preset)
        {
            if (!scanned || scanning || dialogOpen) return;
            bool maximum = preset == Presets.Maximum;
            string name = maximum ? "Maximum" : "Recommended";
            List<Tweak> off = Presets.Pick(preset).Where(t => Known.Unavailable(t) == null && !Known.IsOn(t)).ToList();
            if (off.Count == 0)
            {
                Ask("Nothing to do", "Every setting in " + name + " is already on.", null, null, false, null);
                return;
            }
            if (Env.PrivateCopy)
            {
                Ask("Reopen RigTune first", "Another app opened RigTune, so changes made here wouldn't reach Windows.", off.Select(Planned).ToList(), "Reopen normally", false, Reopen);
                return;
            }

            List<Tweak> now = off.Where(t => Known.WhyNot(t) == null).ToList();
            List<string> later = off.Except(now).Select(t => t.Title).ToList();
            List<TextRow> lines = now.Select(Planned).ToList();
            if (later.Count > 0) lines.Add(new TextRow { Kind = "Admin", Title = Fmt.Count(later.Count, "more needs", "more need") + " administrator rights", Detail = string.Join(", ", later) + "." });
            Action elevate = () => RestartElevated("tweaks");
            if (now.Count == 0)
            {
                Ask("Administrator rights needed", "Every setting left in " + name + " needs them.", lines, Env.IsAdmin ? null : "Restart as administrator", false, elevate);
                return;
            }

            List<KeyValuePair<Tweak, bool>> changes = now.Select(t => new KeyValuePair<Tweak, bool>(t, true)).ToList();
            string text = "RigTune turns on " + Fmt.Count(now.Count, "setting", "settings") + ". " +
                          (now.Any(t => t.Cost.Length > 0) ? (now.Count == 1 ? "Its trade-off is written below. " : "Where one has a trade-off, it's written below. ") : "") +
                          "Protections like Memory integrity stay as they are. The Undo page can put everything back.";
            if (!Env.IsAdmin) // a restore point needs administrator rights, so only the restart is offered
                Ask("Turn on " + name + "?", text, lines, "Turn on " + now.Count, false, () => Run(new List<CleanItem>(), changes, later, false),
                    later.Count > 0 ? "Restart as administrator" : null, later.Count > 0 ? elevate : null);
            else
                Ask("Turn on " + name + "?", text, lines, "Turn on " + now.Count, false, () => Run(new List<CleanItem>(), changes, later, false),
                    "Restore point first", () => Run(new List<CleanItem>(), changes, later, true));
        }

        // ---------------------------------------------------------------- saved settings

        void SaveSettingsFile()
        {
            if (!scanned) return;
            string path = Shell.PickSave(Presets.FileName, "Text file|*.txt");
            if (path == null) return;
            try
            {
                File.WriteAllText(path, Presets.Save());
                Say(Level.Good, "Saved which settings are on to " + Path.GetFileName(path) + ". Load it on another PC from this page.");
            }
            catch (IOException ex) { Say(Level.Bad, "Couldn't save the file: " + ex.Message); }
            catch (UnauthorizedAccessException) { Say(Level.Bad, "Windows didn't allow saving there. Pick another folder."); }
        }

        void LoadSettingsFile()
        {
            if (!scanned || scanning || dialogOpen) return;
            string path = Shell.PickOpen("Text file|*.txt");
            if (path == null) return;
            List<KeyValuePair<Tweak, bool>> changes;
            try { changes = Presets.Changes(File.ReadAllText(path)); }
            catch (InvalidDataException ex) { Say(Level.Bad, ex.Message); return; }
            catch (IOException ex) { Say(Level.Bad, "Couldn't read the file: " + ex.Message); return; }
            catch (UnauthorizedAccessException) { Say(Level.Bad, "Windows didn't allow reading that file."); return; }

            string file = Path.GetFileName(path);
            if (changes.Count == 0) { Ask("Nothing to change", "This PC already matches " + file + ".", null, null, false, null); return; }
            if (Env.PrivateCopy) { Ask("Reopen RigTune first", "Another app opened RigTune, so changes made here wouldn't reach Windows.", null, "Reopen normally", false, Reopen); return; }

            List<KeyValuePair<Tweak, bool>> now = changes.Where(c => Known.WhyNot(c.Key) == null).ToList();
            List<string> later = changes.Except(now).Select(c => c.Key.Title).ToList();
            List<TextRow> lines = now.Select(c => new TextRow { Kind = "Change", Title = Presets.Describe(c), Detail = c.Value ? Planned(c.Key).Detail : "" }).ToList();
            if (later.Count > 0) lines.Add(new TextRow { Kind = "Admin", Title = Fmt.Count(later.Count, "more needs", "more need") + " administrator rights", Detail = string.Join(", ", later) + "." });
            if (now.Count == 0)
            {
                Ask("Administrator rights needed", "Every change in " + file + " needs them.", lines, Env.IsAdmin ? null : "Restart as administrator", false, () => RestartElevated("tweaks"));
                return;
            }
            Ask("Load " + file + "?", "RigTune makes " + Fmt.Count(now.Count, "change", "changes") + " so this PC matches the file. Security settings never come from a file. The Undo page can put everything back.",
                lines, "Make " + Fmt.Count(now.Count, "change", "changes"), false, () => Run(new List<CleanItem>(), now, later, false));
        }

        // ---------------------------------------------------------------- a protection, only on purpose

        /// <summary>Asks before a setting that weakens a protection goes on. Saying no leaves everything as it was.</summary>
        void AskWeaken(Tweak t, SwitchRow row)
        {
            Ask(t.Title + "?", t.What + " " + t.Cost + (t.After == "restart" ? " Restart Windows to finish." : "") + " RigTune never does this in a preset.",
                null, "Turn it off", true, async () =>
                {
                    string error = await Attempt(() => TweakEngine.Set(t, true));
                    if (error != null) Say(Level.Bad, error);
                    else
                    {
                        if (t.After != null) waiting.Add(t.Id);
                        Say(Level.Warn, t.Done + ". Turn the switch back off to protect this PC again.");
                    }
                    ReadTweak(t, row);
                    RefreshUndo();
                });
            onClosed = () => ReadTweak(t, row); // cancelled: the switch goes back
        }

        // ---------------------------------------------------------------- tools on the Undo page

        void BuildTools()
        {
            string admin = Env.Blocked(true, false);
            ToolRows = new List<TextRow>
            {
                new TextRow(Level.Info, "Restore point", "A snapshot of Windows' settings and system files. Settings › System › Recovery can take the whole PC back to it.")
                {
                    ActionText = "Make one now", CanAct = admin == null, Why = admin,
                    Action = new Command(MakeRestorePoint)
                },
                new TextRow(Level.Info, "Restart File Explorer", "Applies taskbar, Start and File Explorer changes without signing out. Open folder windows close.")
                {
                    ActionText = "Restart", Action = new Command(RestartExplorer)
                }
            };
        }

        bool toolBusy;

        async void MakeRestorePoint()
        {
            if (toolBusy) return;
            toolBusy = true;
            Say(Level.Info, "Asking Windows for a restore point. This can take a minute…");
            string refused = await Task.Run(() => Sys.CreateRestorePoint("RigTune"));
            toolBusy = false;
            if (refused != null) Say(Level.Bad, refused);
            else Say(Level.Good, "Windows made a restore point. It keeps one a day, so if you made one in the last 24 hours, that one stays instead.");
        }

        async void RestartExplorer()
        {
            if (toolBusy) return;
            toolBusy = true;
            string error = await Attempt(() => Sys.RestartExplorer());
            toolBusy = false;
            if (error != null) Say(Level.Bad, error);
            else Say(Level.Good, "File Explorer restarted.");
        }
    }
}
