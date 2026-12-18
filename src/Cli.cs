using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RigTune
{
    /// <summary>
    /// RigTune without its window, for scripts:
    ///   --status                       which settings are on
    ///   --apply recommended|maximum    turns on a preset (add --restore-point to make one first)
    ///   --undo-all                     puts back everything RigTune changed
    /// Exit code 0: done, 1: something failed or was skipped, 2: not understood.
    /// </summary>
    static class Cli
    {
        public static bool Wants(string[] args)
        {
            return args.Any(a => a == "--status" || a == "--apply" || a == "--undo-all" || a == "--help" || a == "/?");
        }

        public static int Run(string[] args, TextWriter output)
        {
            if (args.Contains("--status")) return Status(output);
            int i = Array.IndexOf(args, "--apply");
            if (i >= 0) return i + 1 < args.Length ? Apply(args[i + 1].ToLowerInvariant(), args.Contains("--restore-point"), output) : Usage(output);
            if (args.Contains("--undo-all")) return UndoAll(output);
            Usage(output);
            return 0;
        }

        static int Usage(TextWriter output)
        {
            output.WriteLine("RigTune.exe --status                        Shows which settings are on.");
            output.WriteLine("RigTune.exe --apply recommended|maximum     Turns on a preset. Add --restore-point to make one first.");
            output.WriteLine("RigTune.exe --undo-all                      Puts back every setting RigTune changed.");
            output.WriteLine("Presets never turn off a security protection. Everything can be undone in the window or with --undo-all.");
            return 2;
        }

        static int Status(TextWriter output)
        {
            foreach (string group in new[] { Catalog.Games, Catalog.Speed, Catalog.Network, Catalog.Background, Catalog.Storage, Catalog.Security })
            {
                output.WriteLine(group);
                foreach (Tweak t in Catalog.All.Where(t => t.Group == group))
                {
                    string why = Known.Unavailable(t);
                    string state = why != null ? "n/a" : Known.IsOn(t) ? "on" : "off";
                    output.WriteLine("  " + state.PadRight(5) + t.Title + (why != null ? "  (" + why + ")" : Known.HeldBack(t) != null ? "  (" + Known.HeldBack(t) + ")" : t.Suggested && state == "off" ? "  (recommended)" : ""));
                }
            }
            output.WriteLine(Journal.Load().Count + " change(s) by RigTune can be undone.");
            return 0;
        }

        static int Apply(string preset, bool restorePoint, TextWriter output)
        {
            if (preset != Presets.Recommended && preset != Presets.Maximum) return Usage(output);
            if (Refused(output)) return 1;

            List<Tweak> off = Presets.Pick(preset).Where(t => Known.Unavailable(t) == null && !Known.IsOn(t)).ToList();
            if (off.Count == 0) { output.WriteLine("Every setting in this preset is already on."); return 0; }

            if (restorePoint)
            {
                output.WriteLine("Asking Windows for a restore point…");
                string refused = Sys.CreateRestorePoint("Before RigTune changed settings");
                if (refused != null) { output.WriteLine(refused + " Nothing was changed."); return 1; }
            }

            int failed = 0;
            bool restart = false;
            foreach (Tweak t in off)
            {
                string blocked = Known.WhyNot(t);
                if (blocked != null) { output.WriteLine("  skipped  " + t.Title + ": " + blocked); failed++; continue; }
                try
                {
                    string also = t.AlsoChanges();
                    TweakEngine.Set(t, true);
                    output.WriteLine("  on       " + t.Done + (also != null ? ". " + also : ""));
                    restart |= t.After == "restart";
                }
                catch (TweakException ex) { output.WriteLine("  failed   " + t.Title + ": " + ex.Message); failed++; }
                catch (Exception ex) { Log.Write("Command line: " + t.Id + ": " + ex); output.WriteLine("  failed   " + t.Title + ": " + ex.Message); failed++; }
            }
            if (restart) output.WriteLine("Restart Windows to finish.");
            output.WriteLine("RigTune.exe --undo-all puts these back.");
            return failed == 0 ? 0 : 1;
        }

        static int UndoAll(TextWriter output)
        {
            if (Refused(output)) return 1;
            List<JournalEntry> all = Journal.Load();
            all.Reverse(); // newest first: a later change may sit inside a key an earlier one made
            if (all.Count == 0) { output.WriteLine("RigTune hasn't changed any settings."); return 0; }
            int failed = 0;
            foreach (JournalEntry e in all)
            {
                try
                {
                    TweakEngine.Undo(e);
                    output.WriteLine("  back     " + e.Title);
                }
                catch (TweakException ex) { output.WriteLine("  failed   " + e.Title + ": " + ex.Message); failed++; }
                catch (Exception ex) { Log.Write("Command line undo: " + e.Id + ": " + ex); output.WriteLine("  failed   " + e.Title + ": " + ex.Message); failed++; }
            }
            return failed == 0 ? 0 : 1;
        }

        /// <summary>Inside another app's private copy of the settings, a change would look done and reach nothing.</summary>
        static bool Refused(TextWriter output)
        {
            if (!Sys.RunsInPrivateCopy()) return false;
            output.WriteLine("Another app started RigTune with its own copy of your settings, so nothing here would reach Windows. Run it from a normal terminal.");
            return true;
        }
    }
}
