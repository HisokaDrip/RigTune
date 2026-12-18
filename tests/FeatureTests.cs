using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using RigTune.Ui;

namespace RigTune.Tests
{
    /// <summary>The features that came over from OptiToggle: new settings, presets, saved settings, tools and the command line.</summary>
    static class FeatureTests
    {
        static readonly Guid Copy = PowerPlanTweak.Copy;

        // ================================================================ new kinds of setting

        public static void The_Ultimate_plan_is_copied_switched_to_and_removed_again_on_undo()
        {
            string before = FakePc.Dump();
            Tweak t = Catalog.Find("ultimate");
            Check.That(!t.IsOn(), "Balanced at first");
            TweakEngine.Set(t, true);
            Check.Same(Copy, FakePc.Plan, "RigTune's own copy is active");
            TweakEngine.Undo(Journal.Find("ultimate"));
            Check.Same(Native.PlanBalanced, FakePc.Plan, "the old plan is back");
            Check.That(!FakePc.Plans.ContainsKey(Copy), "and the copy is gone");
            Check.Same(before, FakePc.Dump(), "nothing else changed");
        }

        public static void An_Ultimate_plan_another_app_made_is_used_and_kept()
        {
            var theirs = new Guid("aaaaaaaa-1111-2222-3333-444444444444");
            FakePc.Plans[theirs] = "Ultimate Performance";
            Tweak t = Catalog.Find("ultimate");
            TweakEngine.Set(t, true);
            Check.Same(theirs, FakePc.Plan, "the existing copy is switched to");
            Check.That(!FakePc.Plans.ContainsKey(Copy), "no second copy");
            TweakEngine.Undo(Journal.Find("ultimate"));
            Check.That(FakePc.Plans.ContainsKey(theirs), "their plan stays");
        }

        public static void Power_values_go_back_into_the_plan_they_came_from()
        {
            Tweak epp = Catalog.Find("epp");
            TweakEngine.Set(epp, true);
            FakePc.Plan = Native.PlanHighPerformance; // someone switches plan afterwards
            TweakEngine.Undo(Journal.Find("epp"));
            string balanced = Native.PlanBalanced + "|54533251-82be-4824-96c1-47b60b740d00|36687f9e-e3a5-4dbf-b1dc-15eb381c6863";
            Check.Same(45, FakePc.OtherPlanPowerAc[balanced], "the Balanced plan gets its value back, not the plan that's active now");
        }

        public static void Several_services_switch_together_and_a_missing_one_is_skipped()
        {
            string before = FakePc.Dump();
            Tweak t = Catalog.Find("xbox");
            Check.Same(null, t.Unavailable(), "available with three of four installed");
            TweakEngine.Set(t, true);
            Check.That(new[] { "XblAuthManager", "XblGameSave", "XboxNetApiSvc" }.All(s => FakePc.Services[s] == 4), "all installed ones are off");
            Check.That(!FakePc.Services.ContainsKey("XboxGipSvc"), "the missing one isn't created");
            TweakEngine.Undo(Journal.Find("xbox"));
            Check.Same(before, FakePc.Dump(), "each comes back to its own start mode");
        }

        public static void Telemetry_tasks_switch_off_and_each_comes_back_as_it_was()
        {
            string before = FakePc.Dump();
            Tweak t = Catalog.Find("teltasks");
            TweakEngine.Set(t, true);
            Check.That(FakePc.Tasks.Values.All(v => v == 0), "every task is off");
            Check.That(!FakePc.Tasks.ContainsKey(@"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip"), "a task that isn't there stays missing");
            TweakEngine.Undo(Journal.Find("teltasks"));
            Check.Same(before, FakePc.Dump(), "the one that was already off stays off");
        }

        public static void A_task_Windows_protects_never_leaves_the_others_half_changed()
        {
            const string experience = @"\Microsoft\Windows\Application Experience\", guarded = experience + "SdbinstMergeDbTask", patch = experience + "PcaPatchDbTask";
            const string consolidator = @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator";
            Tweak t = Catalog.Find("teltasks");
            FakePc.Tasks[guarded] = 1; FakePc.ProtectedTasks.Add(guarded);
            string before = FakePc.Dump();
            TweakEngine.Set(t, true);
            Check.That(t.IsOn() && FakePc.Tasks[guarded] == 1, "the protected task is left alone and the rest are off");
            TweakEngine.Undo(Journal.Find("teltasks"));
            Check.Same(before, FakePc.Dump(), "undo");

            // An entry left by an earlier RigTune, which stopped halfway at the protected task.
            FakePc.Tasks[patch] = 0;
            var stuck = new JournalEntry { Id = "teltasks", Title = t.Title, When = DateTime.Now, NeedsAdmin = true };
            foreach (string name in new[] { patch, guarded }) stuck.Extra["task:" + name] = "1";
            Journal.Put(stuck);
            TweakEngine.Undo(Journal.Find("teltasks"));
            Check.That(FakePc.Dump() == before && !Journal.Has("teltasks"), "the stuck entry can be undone now");

            // Another task turns out to be protected: all or nothing.
            FakePc.Tasks[consolidator] = 1; FakePc.ProtectedTasks.Add(consolidator);
            before = FakePc.Dump();
            Check.Throws(() => TweakEngine.Set(t, true), "a protected task");
            Check.Same(before, FakePc.Dump(), "the ones already switched off are back on");
            Check.That(!Journal.Has("teltasks"), "and nothing is left to undo");
        }

        public static void Memory_integrity_is_never_in_a_preset_or_a_file_and_is_left_alone_when_locked()
        {
            Check.That(Presets.Pick(Presets.Maximum).All(t => !t.Weakens && t.Group != Catalog.Security), "Maximum leaves protections alone");
            Reg.Set(Hive.Machine, MemoryIntegrityTweak.Key, "Enabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
            Check.That(Presets.Changes("RigTune settings 1\non hvci\non fileext\n").Count == 0, "a file can't turn a protection off");
            Reg.Set(Hive.Machine, MemoryIntegrityTweak.Key, "Locked", 1, Microsoft.Win32.RegistryValueKind.DWord);
            Check.That(Catalog.Find("hvci").Unavailable() != null, "locked: RigTune doesn't touch it");
        }

        public static void Memory_integrity_asks_first_and_saying_no_changes_nothing()
        {
            Reg.Set(Hive.Machine, MemoryIntegrityTweak.Key, "Enabled", 1, Microsoft.Win32.RegistryValueKind.DWord);
            string before = FakePc.Dump();
            using (var s = new Session("tweaks"))
            {
                const string name = "Turn off Memory integrity while gaming";
                s.Flip(name);
                Check.That(s.Model.DialogOpen && s.Shows("never does this in a preset"), "it warns first: " + s.AllText);
                s.Press("Cancel");
                Check.Same(false, s.Switch(name).IsChecked, "the switch goes back");
                Check.Same(before, FakePc.Dump(), "nothing changed");

                s.Flip(name);
                s.Press("Turn it off");
                s.Until(() => Journal.Has("hvci"), "the change");
                Check.Same(0, Reg.Int(Hive.Machine, MemoryIntegrityTweak.Key, "Enabled"), "off after saying yes");
                s.Until(() => s.Switch(name).IsChecked == true, "the switch");
            }
        }

        // ================================================================ the power mode against the plan

        static readonly Guid Best = Native.OverlayBestPerformance, Battery = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        const string Cpu = "54533251-82be-4824-96c1-47b60b740d00|", Park = "0cc5b647-c1df-4637-891a-dec35c31858", Epp = "36687f9e-e3a5-4dbf-b1dc-15eb381c686";

        /// <summary>Power modes as a real laptop ships them: both park cores and set their own EPP.</summary>
        static void ModesOverride()
        {
            foreach (Guid mode in new[] { Best, Battery })
            {
                FakePc.ModeValues[mode + "|" + Park + "3"] = 4;
                FakePc.ModeValues[mode + "|" + Epp + "3"] = FakePc.ModeValues[mode + "|" + Epp + "4"] = mode == Best ? 25 : 60;
            }
        }

        static void TunePlan()
        {
            FakePc.PowerAc[Cpu + Park + "3"] = FakePc.PowerAc[Cpu + Park + "4"] = 100;
            foreach (string n in new[] { "3", "4", "5" }) FakePc.PowerAc[Cpu + Epp + n] = 0;
        }

        static string States() { return string.Join(" ", new[] { "powermode", "unpark", "epp" }.Select(id => id + "=" + (Catalog.Find(id).IsOn() ? "on" : "off"))); }

        public static void A_setting_the_power_mode_overrides_is_not_shown_as_on()
        {
            ModesOverride(); TunePlan(); FakePc.Mode = Best;
            FakePc.PowerAc[Cpu + "45bcc044-d885-43e2-8605-ee0ec6e96b59"] = 100;
            Check.Same("powermode=on unpark=off epp=off", States(), "Best performance wins over the plan");
            Check.That(Known.HeldBack(Catalog.Find("unpark")) != null && Known.HeldBack(Catalog.Find("epp")) != null, "and RigTune says why");
            Check.That(Catalog.Find("boostpolicy").IsOn(), "a setting the mode leaves alone still counts");
            FakePc.Mode = Guid.Empty;
            Check.Same("powermode=off unpark=on epp=on", States(), "the Balanced mode leaves the plan alone");
            Check.That(Catalog.Find("powermode").Unavailable() != null, "Best performance can't be switched on over stronger settings");
            FakePc.Mode = Best; FakePc.Plan = Native.PlanHighPerformance;
            Check.That(Catalog.Find("unpark").IsOn(), "modes only count with the Balanced plan");
        }

        public static void Unpark_and_EPP_move_the_power_mode_out_of_the_way_and_undo_is_exact_in_any_order()
        {
            string[][] orders = { new[] { "powermode", "unpark", "epp" }, new[] { "powermode", "epp", "unpark" }, new[] { "unpark", "powermode", "epp" },
                                  new[] { "unpark", "epp", "powermode" }, new[] { "epp", "powermode", "unpark" }, new[] { "epp", "unpark", "powermode" } };
            foreach (Guid start in new[] { Best, Battery, Guid.Empty })
                foreach (bool tuned in new[] { false, true })
                    foreach (bool modeFirst in new[] { false, true })
                        foreach (string[] on in new[] { new[] { "unpark", "epp" }, new[] { "epp", "unpark" } })
                            foreach (string[] undo in orders)
                                foreach (bool flip in new[] { false, true })
                                {
                                    FakePc.Reset(); ModesOverride(); if (tuned) TunePlan(); FakePc.Mode = start;
                                    string what = "start=" + start + " tuned=" + tuned + " modeFirst=" + modeFirst + " on=" + string.Join(",", on) + " undo=" + string.Join(",", undo) + " flip=" + flip;
                                    string before = FakePc.Dump();
                                    if (modeFirst && Catalog.Find("powermode").Unavailable() == null) TweakEngine.Set(Catalog.Find("powermode"), true);
                                    foreach (string id in on) TweakEngine.Set(Catalog.Find(id), true);
                                    Check.Same("powermode=off unpark=on epp=on", States(), what + ": both work");
                                    Check.Same(Guid.Empty, FakePc.Mode, what + ": the mode is Balanced");

                                    if (flip) // switched off by hand first, then whatever is left is undone
                                        foreach (string id in undo.Where(i => Journal.Has(i) && Catalog.Find(i).IsOn()))
                                        {
                                            TweakEngine.Set(Catalog.Find(id), false);
                                            Check.That(!Catalog.Find(id).IsOn(), what + ": " + id + " switches off");
                                        }
                                    foreach (string id in undo.Where(Journal.Has).ToList()) TweakEngine.Undo(Journal.Find(id));
                                    Check.Same(0, Journal.Load().Count, what + ": nothing left to undo");
                                    Check.Same(before, FakePc.Dump(), what + ": everything is back");
                                }
        }

        public static void Undoing_one_power_setting_leaves_the_other_one_working()
        {
            foreach (string first in new[] { "unpark", "epp" })
                foreach (string undone in new[] { "unpark", "epp" })
                {
                    FakePc.Reset(); ModesOverride(); FakePc.Mode = Best;
                    string before = FakePc.Dump(), second = first == "epp" ? "unpark" : "epp", kept = undone == "epp" ? "unpark" : "epp";
                    TweakEngine.Set(Catalog.Find(first), true);
                    TweakEngine.Set(Catalog.Find(second), true);
                    TweakEngine.Undo(Journal.Find(undone));
                    Check.That(Catalog.Find(kept).IsOn() && !Catalog.Find(undone).IsOn(), kept + " still works after undoing " + undone + ": " + States());
                    TweakEngine.Undo(Journal.Find(kept));
                    Check.Same(before, FakePc.Dump(), "and the mode comes back with the last one");
                }
        }

        public static void Undoing_everything_uses_what_earlier_power_undos_changed()
        {
            ModesOverride(); TunePlan();
            string before = FakePc.Dump();
            foreach (string step in new[] { "unpark off", "epp off", "powermode on", "unpark on" })
                TweakEngine.Set(Catalog.Find(step.Split(' ')[0]), step.EndsWith(" on", StringComparison.Ordinal));
            List<JournalEntry> all = Journal.Load(); // loaded once: undoing Best performance changes Unpark's entry after this
            all.Reverse();
            foreach (JournalEntry e in all) TweakEngine.Undo(e);
            Check.Same(before, FakePc.Dump(), "the mode isn't switched to one RigTune itself had set");
        }
        public static void Any_mix_of_power_changes_can_be_undone_all_at_once()
        {
            string[] ids = { "powermode", "unpark", "epp", "cpumin", "boostpolicy" };
            for (int seed = 0; seed < 250; seed++)
            {
                var random = new Random(seed);
                FakePc.Reset(); ModesOverride();
                if (random.Next(2) == 0) TunePlan();
                FakePc.Mode = new[] { Best, Battery, Guid.Empty }[random.Next(3)];
                string before = FakePc.Dump(), did = "seed " + seed + " from " + FakePc.Mode + ": " + States() + " |";
                for (int step = 0; step < 8; step++)
                {
                    Tweak t = Catalog.Find(ids[random.Next(ids.Length)]);
                    bool on = random.Next(2) == 0;
                    if (TweakEngine.WhyNot(t) != null) continue;
                    did += " " + t.Id + "=" + (on ? "on" : "off");
                    TweakEngine.Set(t, on);
                    Check.Same(on, t.IsOn(), did + ": it took");
                    Check.Same(t.IsOn(), Known.IsOn(t), did + ": and the window knows");
                }
                foreach (string id in ids) Check.Same(Catalog.Find(id).IsOn(), Known.IsOn(Catalog.Find(id)), did + ": " + id + " is up to date too");

                List<JournalEntry> all = Journal.Load(); // the window loads the list once, then works through it, newest first
                all.Reverse();
                foreach (JournalEntry e in all) TweakEngine.Undo(e);
                Check.Same(before, FakePc.Dump(), did + ": undo everything");
            }
        }
        public static void On_battery_nothing_changes_when_the_power_mode_is_in_the_way()
        {
            ModesOverride(); FakePc.Mode = Best; FakePc.Battery = true;
            string before = FakePc.Dump();
            string said = Check.Throws(() => TweakEngine.Set(Catalog.Find("unpark"), true), "on battery");
            Check.That(said.Contains("Plug in the charger"), said);
            Check.Same(before, FakePc.Dump(), "nothing changed");
            Check.That(!Journal.Has("unpark"), "and nothing to undo");

            FakePc.Battery = false;
            TweakEngine.Set(Catalog.Find("unpark"), true);
            string during = FakePc.Dump();
            FakePc.Battery = true;
            Check.Throws(() => TweakEngine.Undo(Journal.Find("unpark")), "undo on battery");
            Check.Same(during, FakePc.Dump(), "a refused undo changes nothing");
            Check.That(Journal.Has("unpark"), "and can be tried again");
            FakePc.Battery = false;
            TweakEngine.Undo(Journal.Find("unpark"));
            Check.Same(before, FakePc.Dump(), "plugged in, it works");
        }

        public static void Presets_files_and_the_command_line_never_mix_Best_performance_with_settings_it_overrides()
        {
            Check.That(Presets.Pick(Presets.Recommended).Any(t => t.Id == "powermode"), "recommended where nothing clashes");
            ModesOverride(); TunePlan(); FakePc.Mode = Best; Known.ForgetAll();
            foreach (string preset in new[] { Presets.Recommended, Presets.Maximum })
                Check.That(Presets.Pick(preset).All(t => t.Id != "powermode"), preset + " leaves it out here");
            Check.That(!Catalog.Find("powermode").Suggested, "and nothing recommends it");
            FakePc.Mode = Guid.Empty; FakePc.PowerAc[Cpu + Park + "4"] = 0; FakePc.PowerAc[Cpu + Epp + "3"] = 45; Known.ForgetAll();
            Check.Same("unpark epp", string.Join(" ", Presets.Changes("RigTune settings 1\non powermode\non unpark\non epp\n").Select(c => c.Key.Id)), "a file from another PC");

            FakePc.Reset(); ModesOverride(); FakePc.Mode = Best;
            string before = FakePc.Dump();
            var output = new StringWriter();
            Check.Same(0, Cli.Run(new[] { "--apply", "recommended" }, output), "apply: " + output);
            Check.Same("powermode=off unpark=on epp=on", States(), "the stronger settings win");
            Check.That(output.ToString().Contains("power mode from Best performance to Balanced"), "and it says what else changed: " + output);
            Check.Same(0, Cli.Run(new[] { "--undo-all" }, new StringWriter()), "undo");
            Check.Same(before, FakePc.Dump(), "all back, the mode included");
        }

        public static void The_window_shows_the_clash_fixes_it_and_updates_every_linked_switch()
        {
            ModesOverride(); TunePlan(); FakePc.Mode = Best;
            const string mode = "Best performance when plugged in", unpark = "Unpark all CPU cores when plugged in", epp = "Instant CPU clock boost when plugged in (EPP 0%)";
            using (var s = new Session("tweaks"))
            {
                Check.That(s.Switch(mode).IsChecked == true && s.Switch(unpark).IsChecked == false && s.Switch(epp).IsChecked == false, "honest at first");
                Check.That(s.Shows("Overridden by the power mode"), "with the reason");
                s.Press("Apply Recommended…");
                Check.That(s.Shows("Also switches the plugged-in power mode from Best performance to Balanced"), "the preset says so first: " + s.AllText);
                s.Press("Cancel");

                s.Flip(unpark);
                s.Until(() => s.Switch(unpark).IsChecked == true && s.Switch(epp).IsChecked == true && s.Switch(mode).IsChecked == false, "all three switches");
                Check.That(!s.Switch(mode).IsEnabled && s.Shows("Would override 2 stronger settings"), "Best performance explains itself: " + s.AllText);
                Check.That(s.Model.Message.Contains("power mode is now Balanced"), "and the message says what else changed: " + s.Model.Message);
            }
        }
        // ================================================================ presets and saved settings

        public static void Maximum_turns_on_everything_except_protections_and_Undo_puts_it_all_back()
        {
            string before = FakePc.Dump();
            using (var s = new Session("tweaks"))
            {
                s.Press("Apply Maximum…");
                Check.That(s.Shows("Protections like Memory integrity stay as they are"), "it says what it leaves alone: " + s.AllText);
                PressStarting(s, "Turn on ");
                s.Until(() => !s.Model.DialogBusy, "the changes");
                Check.That(s.Model.DialogLines.All(l => l.Kind != "Bad"), "nothing failed: " + string.Join("; ", s.Model.DialogLines.Select(l => l.Title + " " + l.Detail)));
                foreach (Tweak t in Presets.Pick(Presets.Maximum).Where(t => t.Unavailable() == null))
                    Check.That(t.IsOn(), t.Id + " is on");
                Check.That(!Catalog.Find("hvci").IsOn() || before.Contains("Enabled=0"), "Memory integrity wasn't touched");
                s.Press("Done");
                s.Until(() => s.Model.NotScanning, "the scan");

                s.Go("Undo");
                s.Press("Undo everything…");
                s.Press("Undo everything");
                s.Until(() => !s.Model.HasUndo && s.Model.NotScanning, "undo");
            }
            Check.Same(before, FakePc.Dump(), "everything is back");
        }

        public static void A_restore_point_can_come_first_and_if_Windows_refuses_nothing_changes()
        {
            FakePc.RestorePointRefusal = "System Restore is turned off for this drive.";
            string before = FakePc.Dump();
            using (var s = new Session("tweaks"))
            {
                s.Press("Apply Recommended…");
                s.Press("Restore point first");
                s.Until(() => !s.Model.DialogBusy, "the attempt");
                Check.That(s.Shows("Nothing was changed"), "it says so: " + s.AllText);
                Check.Same(before, FakePc.Dump(), "and means it");
                s.Press("Done");
                s.Until(() => s.Model.NotScanning, "the scan");

                FakePc.RestorePointRefusal = null;
                s.Press("Apply Recommended…");
                s.Press("Restore point first");
                s.Until(() => !s.Model.DialogBusy, "the changes");
                Check.Same(1, FakePc.RestorePoints.Count, "one restore point");
                Check.That(Journal.Load().Count > 0, "then the settings changed");
                s.Press("Done");
                s.Until(() => s.Model.NotScanning, "the scan");
            }
        }

        public static void Settings_saved_to_a_file_load_back_and_bad_files_are_refused()
        {
            string file = Path.Combine(FakePc.Root, "mine.txt");
            TweakEngine.Set(Catalog.Find("ads"), true);
            TweakEngine.Set(Catalog.Find("transparency"), true);
            using (var s = new Session("tweaks"))
            {
                FakePc.PickedFile = file;
                s.Press("Save these settings to a file…");
                Check.That(File.ReadAllText(file).Contains("on ads") && File.ReadAllText(file).Contains("on transparency"), "saved: " + File.ReadAllText(file));
                Check.That(!File.ReadAllText(file).Contains("fileext"), "security settings aren't saved");
            }

            FakePc.Reset();
            File.WriteAllText(Path.Combine(FakePc.Root, "mine.txt"), "RigTune settings 1\non ads\non transparency\noff gamemode\non nonsense\n");
            File.WriteAllText(Path.Combine(FakePc.Root, "other.txt"), "hello");
            using (var s = new Session("tweaks"))
            {
                FakePc.PickedFile = Path.Combine(FakePc.Root, "other.txt");
                s.Press("Load settings from a file…");
                Check.That(s.Model.HasMessage && s.Model.Message.Contains("isn't a file RigTune saved"), "a stranger's file is refused: " + s.Model.Message);

                FakePc.PickedFile = Path.Combine(FakePc.Root, "mine.txt");
                s.Press("Load settings from a file…");
                Check.That(s.Shows("Turn on: Turn off ads and app suggestions") && s.Shows("Turn off: Game Mode"), "it lists the changes first: " + s.AllText);
                PressStarting(s, "Make ");
                s.Until(() => !s.Model.DialogBusy, "the changes");
                Check.That(Catalog.Find("ads").IsOn() && Catalog.Find("transparency").IsOn() && !Catalog.Find("gamemode").IsOn(), "the PC matches the file");
                s.Press("Done");
                s.Until(() => s.Model.NotScanning, "the scan");
            }
        }

        public static void Search_shows_only_matching_settings()
        {
            using (var s = new Session("tweaks"))
            {
                s.Model.TweakSearch = "xbox";
                Session.Pump();
                List<string> shown = s.Model.ShownTweakGroups.SelectMany(g => g.Rows).Select(r => r.Title).ToList();
                Check.That(shown.Contains("Turn off Xbox services") && shown.All(t => (t + " " + s.Model.ShownTweakGroups.SelectMany(g => g.Rows).First(r => r.Title == t).Note + s.Model.ShownTweakGroups.SelectMany(g => g.Rows).First(r => r.Title == t).Cost).IndexOf("xbox", StringComparison.OrdinalIgnoreCase) >= 0), "only Xbox: " + string.Join(", ", shown));
                s.Model.TweakSearch = "zzzz";
                Session.Pump();
                Check.That(s.Shows("No setting mentions “zzzz”"), "says nothing matches");
                s.Model.TweakSearch = "";
                Session.Pump();
                Check.Same(s.Model.TweakGroups.Count, s.Model.ShownTweakGroups.Count, "everything again");
            }
        }

        // ================================================================ tools and live boost

        public static void Undo_page_tools_make_a_restore_point_and_restart_Explorer()
        {
            using (var s = new Session("undo"))
            {
                s.Press("Make one now", "Restore point");
                s.Until(() => FakePc.RestorePoints.Count == 1 && s.Model.HasMessage, "the restore point");
                s.Press("Restart", "Restart File Explorer");
                s.Until(() => FakePc.ExplorerRestarts == 1 && s.Model.Message == "File Explorer restarted.", "Explorer");
            }
        }

        public static void Apps_can_be_trimmed_one_at_a_time_or_all_without_pausing_them()
        {
            using (var s = new Session("boost"))
            {
                BoostProcessRow brave = s.Model.BoostProcesses.First(r => r.Name == "brave");
                s.Press("Trim brave");
                Check.That(FakePc.Trimmed.SequenceEqual(new[] { 9101, 9102 }), "both brave processes: " + string.Join(",", FakePc.Trimmed));
                Check.That(FakePc.FrozenPids.Count == 0, "nothing is paused");
                Check.That(ReferenceEquals(brave, s.Model.BoostProcesses.First(r => r.Name == "brave")), "the row is kept, so the list doesn't flicker");
                FakePc.Trimmed.Clear();
                s.Press("Trim all");
                Check.That(FakePc.Trimmed.OrderBy(p => p).SequenceEqual(new[] { 9101, 9102, 9201 }), "every listed app, never the protected ones: " + string.Join(",", FakePc.Trimmed));
            }
        }

        // ================================================================ command line

        public static void The_command_line_shows_applies_and_undoes()
        {
            string before = FakePc.Dump();
            var output = new StringWriter();
            Check.Same(0, Cli.Run(new[] { "--status" }, output), "status");
            Check.That(output.ToString().Contains("on   Game Mode") && output.ToString().Contains("off  Turn off Xbox services") && output.ToString().Contains("n/a"), "it lists settings: " + output);

            output = new StringWriter();
            Check.Same(0, Cli.Run(new[] { "--apply", "maximum" }, output), "apply: " + output);
            Check.That(Presets.Pick(Presets.Maximum).Where(t => t.Unavailable() == null).All(t => t.IsOn()), "everything in Maximum is on");
            Check.That(Journal.Load().Count > 10, "and can be undone");

            output = new StringWriter();
            Check.Same(0, Cli.Run(new[] { "--undo-all" }, output), "undo: " + output);
            Check.Same(before, FakePc.Dump(), "everything is back");

            Check.Same(2, Cli.Run(new[] { "--apply", "everything" }, new StringWriter()), "an unknown preset isn't guessed at");
        }

        static void PressStarting(Session s, string prefix)
        {
            Button b = s.Visible<Button>().FirstOrDefault(x => x.Content is string && ((string)x.Content).StartsWith(prefix, StringComparison.Ordinal));
            Check.That(b != null, "no button starting “" + prefix + "”");
            s.Press((string)b.Content);
        }
    }
}
