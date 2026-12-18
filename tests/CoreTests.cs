using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace RigTune.Tests
{
    /// <summary>Settings, undo, clean-up, startup apps and disk space, against a fake PC.</summary>
    static class CoreTests
    {
        static readonly CancellationToken None = CancellationToken.None;

        static void SetTo(RegSetting s, object value)
        {
            RegistryValueKind kind = value is string ? RegistryValueKind.String : RegistryValueKind.DWord;
            Reg.Set(s.Hive, s.Path, s.Name, value, kind);
        }

        // ================================================================ settings

        public static void Every_setting_goes_on_and_comes_back_exactly()
        {
            int changed = 0;
            foreach (string start in new[] { "missing", "off", "odd" })
                foreach (Tweak t in Catalog.All)
                {
                    FakePc.Reset();
                    var reg = t as RegTweak;
                    if (reg != null && start != "missing")
                        foreach (RegSetting s in reg.Settings)
                            SetTo(s, start == "off" ? s.Off ?? (s.Kind == RegistryValueKind.String ? (object)"Off" : 1) : s.Kind == RegistryValueKind.String ? (object)"Something=7;Else=x" : 77);
                    if (start == "odd") { FakePc.MenuDelay = 250; FakePc.ControlAnimation = false; FakePc.Mode = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"); }

                    string before = FakePc.Dump(), name = t.Id + " from " + start;
                    if (t.Unavailable() != null || t.IsOn()) continue;

                    TweakEngine.Set(t, true);
                    Check.That(t.IsOn(), name + ": should be on");
                    Check.That(FakePc.Dump() != before, name + ": nothing changed");
                    Check.Same(1, Journal.Load().Count, name + ": one undo entry");
                    TweakEngine.Undo(Journal.Find(t.Id));
                    Check.Same(before, FakePc.Dump(), name + ": undo must restore everything");
                    Check.Same(0, Journal.Load().Count, name + ": undo entry should be gone");
                    changed++;

                    TweakEngine.Set(t, true);
                    TweakEngine.Set(t, false);
                    Check.Same(before, FakePc.Dump(), name + ": switching back must restore everything");
                    Check.Same(0, Journal.Load().Count, name + ": switching back leaves nothing to undo");
                }
            Check.That(changed >= 50, "expected at least 50 combinations, ran " + changed);
        }

        public static void Settings_that_are_already_on_are_left_alone()
        {
            foreach (Tweak t in Catalog.All.Where(t => t.Unavailable() == null))
            {
                FakePc.Reset();
                if (!t.IsOn()) TweakEngine.Set(t, true);
                if (Journal.Has(t.Id)) Journal.Remove(t.Id);
                string before = FakePc.Dump();
                TweakEngine.Set(t, true);
                Check.Same(before, FakePc.Dump(), t.Id + " was already on");
                Check.Same(0, Journal.Load().Count, t.Id + ": no credit for something already on");
            }
        }

        public static void Switching_off_something_that_was_on_can_be_undone()
        {
            foreach (Tweak t in Catalog.All.Where(t => !t.SecurityFix && t.Unavailable() == null))
            {
                FakePc.Reset();
                TweakEngine.Set(t, true);
                if (Journal.Has(t.Id)) Journal.Remove(t.Id);
                string on = FakePc.Dump();
                TweakEngine.Set(t, false);
                Check.That(!t.IsOn(), t.Id + " should be off");
                TweakEngine.Undo(Journal.Find(t.Id));
                Check.Same(on, FakePc.Dump(), t.Id + ": undo must bring back the on state");
            }
        }

        public static void The_first_old_value_is_kept_through_several_changes()
        {
            Tweak t = Catalog.Find("storagesense");
            const string path = @"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy";
            Reg.Set(Hive.User, path, "01", 0, RegistryValueKind.DWord);
            Reg.Set(Hive.User, path, "2048", 14, RegistryValueKind.DWord);
            string before = FakePc.Dump();
            TweakEngine.Set(t, true);
            Reg.Set(Hive.User, path, "01", 0, RegistryValueKind.DWord); // someone else switches it off
            TweakEngine.Set(t, true);
            Check.Same(30, Reg.Int(Hive.User, path, "2048"), "monthly");
            TweakEngine.Undo(Journal.Find(t.Id));
            Check.Same(before, FakePc.Dump(), "the very first values must come back");
        }

        public static void Windowed_games_keeps_the_other_graphics_choices()
        {
            const string path = @"Software\Microsoft\DirectX\UserGpuPreferences", name = "DirectXUserGlobalSettings";
            Reg.Set(Hive.User, path, name, "VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;AutoHDREnable=1;", RegistryValueKind.String);
            TweakEngine.Set(Catalog.Find("windowed"), true);
            Check.Same("VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;AutoHDREnable=1;", Reg.Text(Hive.User, path, name), "only one switch may change");
            TweakEngine.Set(Catalog.Find("vrr"), true);
            Check.Same("VRROptimizeEnable=1;SwapEffectUpgradeEnable=1;AutoHDREnable=1;", Reg.Text(Hive.User, path, name), "vrr updates independently");
        }

        public static void Hardware_power_service_fsutil_and_nic_tweaks_round_trip()
        {
            string before = FakePc.Dump();
            foreach (string id in new[] { "unpark", "epp", "boostpolicy", "pcieaspm", "usbsuspend", "sysmain", "telemetry", "ntfsio", "tcpnodelay" })
            {
                Tweak t = Catalog.Find(id);
                Check.That(t != null && !t.IsOn(), id + " starts off");
                TweakEngine.Set(t, true);
                Check.That(t.IsOn(), id + " goes on");
                TweakEngine.Undo(Journal.Find(id));
                Check.Same(before, FakePc.Dump(), id + " restores exact pre-change state");
            }
        }

        public static void Windows_Update_policies_go_and_unrelated_ones_stay()
        {
            const string policy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
            Reg.Set(Hive.Machine, policy, "WUServer", "http://127.0.0.1", RegistryValueKind.String);
            Reg.Set(Hive.Machine, policy, "DoNotConnectToWindowsUpdateInternetLocations", 1, RegistryValueKind.DWord);
            Reg.Set(Hive.Machine, policy, "ExcludeWUDriversInQualityUpdate", 1, RegistryValueKind.DWord);
            Reg.Set(Hive.Machine, policy + @"\AU", "NoAutoUpdate", 1, RegistryValueKind.DWord);
            Reg.Set(Hive.Machine, policy + @"\AU", "UseWUServer", 1, RegistryValueKind.DWord);
            string before = FakePc.Dump();
            Tweak t = Catalog.Find("winupdate");
            Check.That(!t.IsOn(), "updates start blocked");
            TweakEngine.Set(t, true);
            Check.Same(null, Reg.Get(Hive.Machine, policy, "WUServer"), "server policy");
            Check.Same(null, Reg.Get(Hive.Machine, policy + @"\AU", "NoAutoUpdate"), "no-update policy");
            Check.Same(1, Reg.Int(Hive.Machine, policy, "ExcludeWUDriversInQualityUpdate"), "an unrelated policy stays");
            TweakEngine.Undo(Journal.Find("winupdate"));
            Check.Same(before, FakePc.Dump(), "undo");
        }

        public static void Security_settings_are_never_turned_off_unless_RigTune_turned_them_on()
        {
            foreach (Tweak t in Catalog.All.Where(t => t.SecurityFix))
            {
                FakePc.Reset();
                if (!t.IsOn()) { TweakEngine.Set(t, true); Journal.Remove(t.Id); }
                string before = FakePc.Dump();
                Check.Throws(() => TweakEngine.Set(t, false), t.Id + " must not be turned off");
                Check.Same(before, FakePc.Dump(), t.Id + " must stay as it was");
            }
        }

        public static void Nothing_changes_without_the_right_to_change_it()
        {
            foreach (Tweak t in Catalog.All.Where(t => t.Unavailable() == null))
            {
                FakePc.Reset();
                if (t.IsOn()) continue;
                string before = FakePc.Dump();
                if (t.NeedsAdmin)
                {
                    Env.IsAdmin = false;
                    Check.Throws(() => TweakEngine.Set(t, true), t.Id + " without administrator");
                    Env.IsAdmin = true;
                }
                if (t.UserScope)
                {
                    Env.OtherUser = true;
                    Check.Throws(() => TweakEngine.Set(t, true), t.Id + " as another user");
                    Env.OtherUser = false;
                }
                Env.PrivateCopy = true;
                Check.Throws(() => TweakEngine.Set(t, true), t.Id + " in a private copy");
                Env.PrivateCopy = false;
                Check.Same(before, FakePc.Dump(), t.Id + " must be untouched");
                Check.Same(0, Journal.Load().Count, t.Id + ": nothing to undo");
            }
        }

        public static void Power_mode_needs_the_charger()
        {
            FakePc.Battery = true;
            string before = FakePc.Dump();
            string said = Check.Throws(() => TweakEngine.Set(Catalog.Find("powermode"), true), "on battery");
            Check.That(said.Contains("charger"), "the message should mention the charger: " + said);
            Check.Same(before, FakePc.Dump(), "unchanged");
            Check.Same(0, Journal.Load().Count, "nothing to undo");
        }

        public static void A_change_Windows_ignores_is_reported_not_claimed()
        {
            FakePc.HibernationIsStuck = true;
            Check.Throws(() => TweakEngine.Set(Catalog.Find("hibernate"), true), "a stuck setting");
            Check.Same(0, Journal.Load().Count, "nothing to undo");
        }

        class HalfWay : RegTweak
        {
            public override void TurnOn() { Reg.Set(Hive.User, "A", "one", 1, RegistryValueKind.DWord); throw new UnauthorizedAccessException("second write refused"); }
        }

        public static void A_half_finished_change_is_rolled_back()
        {
            Reg.Set(Hive.User, "A", "one", 5, RegistryValueKind.DWord);
            string before = FakePc.Dump();
            var t = new HalfWay { Id = "halfway", Title = "Half way" };
            t.Add(Hive.User, "A", "one", 1, 0).Add(Hive.User, "B", "two", 1, 0);
            Check.Throws(() => TweakEngine.Set(t, true), "half-finished change");
            Check.Same(before, FakePc.Dump(), "rolled back");
            Check.Same(0, Journal.Load().Count, "nothing to undo");
        }

        // ================================================================ undo file

        public static void Every_kind_of_value_survives_the_undo_file()
        {
            var values = new Dictionary<string, KeyValuePair<RegistryValueKind, object>>
            {
                { "dword", Pair(RegistryValueKind.DWord, -1) }, { "qword", Pair(RegistryValueKind.QWord, long.MinValue) },
                { "text", Pair(RegistryValueKind.String, "a <b> & \"c\" \u2713 \u0627") }, { "empty", Pair(RegistryValueKind.String, "") },
                { "space", Pair(RegistryValueKind.String, "  ") }, { "lines", Pair(RegistryValueKind.String, "one\r\ntwo\n\tthree\r") },
                { "expand", Pair(RegistryValueKind.ExpandString, @"%SystemRoot%\x") }, { "multi", Pair(RegistryValueKind.MultiString, new[] { "a", "", " b " }) },
                { "binary", Pair(RegistryValueKind.Binary, new byte[] { 0, 255, 3 }) }, { "", Pair(RegistryValueKind.String, "default value") }
            };
            foreach (var v in values) Reg.Set(Hive.User, "Kinds", v.Key, v.Value.Value, v.Value.Key);
            string before = FakePc.Dump();
            var entry = new JournalEntry { Id = "x", Title = "line\r\nbreak <&>" };
            foreach (string name in values.Keys) entry.Values.Add(RegSnapshot.Take(Hive.User, "Kinds", name));
            entry.Values.Add(RegSnapshot.Take(Hive.User, @"New\Key", "absent"));
            Journal.Put(entry);

            foreach (string name in values.Keys) Reg.Set(Hive.User, "Kinds", name, 1, RegistryValueKind.DWord);
            Reg.Set(Hive.User, @"New\Key", "absent", 1, RegistryValueKind.DWord);
            JournalEntry back = Journal.Find("x");
            Check.Same(entry.Title, back.Title, "title");
            foreach (RegSnapshot s in back.Values) s.Restore();
            Check.Same(before, FakePc.Dump(), "all kinds");
        }

        static KeyValuePair<RegistryValueKind, object> Pair(RegistryValueKind kind, object value) { return new KeyValuePair<RegistryValueKind, object>(kind, value); }

        public static void A_damaged_undo_file_is_kept_aside()
        {
            Directory.CreateDirectory(Env.DataDir);
            File.WriteAllText(Journal.FilePath, "<journal><entry id='gamemode'");
            Check.Same(0, Journal.Load().Count, "nothing readable");
            TweakEngine.Set(Catalog.Find("ads"), true);
            string[] aside = Directory.GetFiles(Env.DataDir, "undo.xml.damaged-*");
            Check.Same(1, aside.Length, "the damaged file must be kept");
            Check.That(File.ReadAllText(aside[0]).Contains("gamemode"), "with its contents");
            Check.Same(1, Journal.Load().Count, "and a new file started");
        }

        public static void Nothing_changes_while_the_undo_file_is_locked()
        {
            TweakEngine.Set(Catalog.Find("ads"), true);
            string before = FakePc.Dump(), undo = File.ReadAllText(Journal.FilePath);
            using (new FileStream(Journal.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                bool refused = false;
                try { TweakEngine.Set(Catalog.Find("transparency"), true); } catch (IOException) { refused = true; }
                Check.That(refused, "must refuse while the old settings can't be saved");
                Check.Same(0, Journal.Load().Count, "display copes with the lock");
            }
            Check.Same(before, FakePc.Dump(), "registry untouched");
            Check.Same(undo, File.ReadAllText(Journal.FilePath), "undo file untouched");
        }

        public static void A_tampered_undo_file_cannot_write_elsewhere()
        {
            TweakEngine.Set(Catalog.Find("ads"), true);
            foreach (string id in new[] { "gamemode", "hibernate", "made-up", "startup:User:x:y" })
            {
                var evil = new JournalEntry { Id = id, Title = "evil" };
                evil.Values.Add(new RegSnapshot { Hive = Hive.Machine, Path = @"SYSTEM\CurrentControlSet\Services\evil", Name = "ImagePath", Existed = true, Kind = RegistryValueKind.String, Data = "evil.exe" });
                evil.Values.Add(new RegSnapshot { Hive = Hive.User, Path = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "evil", Existed = true, Kind = RegistryValueKind.String, Data = "evil.exe" });
                Journal.Put(evil);
                TweakEngine.Undo(Journal.Find(id));
            }
            Check.That(!FakePc.Dump().Contains("evil"), "nothing from the tampered entries may be written");
            Check.Same(1, Journal.Load().Count, "tampered entries are dropped, the real one stays");
        }

        // ================================================================ clean-up

        static CleanItem Item(string id)
        {
            CleanItem i = Cleaner.Build().FirstOrDefault(c => c.Id == id);
            Check.That(i != null, "clean-up item " + id + " is missing");
            Cleaner.Measure(i, None);
            return i;
        }

        public static void Old_files_go_and_recent_ones_stay()
        {
            string t = Env.Temp;
            string old = FakePc.Put(t + @"\old.tmp", 1000, 5), fresh = FakePc.Put(t + @"\fresh.tmp", 2000, 1);
            string deep = FakePc.Put(t + @"\app\a\b\old.bin", 3000, 9), mixed = FakePc.Put(t + @"\app\keep.bin", 10, 0);
            string copied = FakePc.Put(t + @"\copied.txt", 500, 0); File.SetLastWriteTimeUtc(copied, DateTime.UtcNow.AddYears(-2)); // old contents, but copied here today
            string emptyOld = t + @"\empty-old", emptyNew = t + @"\empty-new"; Directory.CreateDirectory(emptyOld); Directory.CreateDirectory(emptyNew); FakePc.Age(emptyOld, 30);
            foreach (string d in new[] { t + @"\app\a\b", t + @"\app\a", t + @"\app" }) FakePc.Age(d, 9);

            CleanItem i = Item("usertemp");
            Check.Same(4000L, i.Bytes, "measured");
            CleanOutcome o = Cleaner.Clean(i, None, null);
            Check.Same(4000L, o.Freed, "freed what was measured");
            Check.Same(2, o.Files, "files");
            Check.That(!File.Exists(old) && !File.Exists(deep) && !Directory.Exists(emptyOld) && !Directory.Exists(t + @"\app\a"), "old things should be gone");
            Check.That(File.Exists(fresh) && File.Exists(mixed) && File.Exists(copied) && Directory.Exists(emptyNew) && Directory.Exists(t), "recent things must stay");
        }

        public static void Files_in_use_and_read_only_files()
        {
            string used = FakePc.Put(Env.Temp + @"\used.log", 100, 9), shared = FakePc.Put(Env.Temp + @"\shared.log", 100, 9), locked = FakePc.Put(Env.Temp + @"\readonly.tmp", 700, 9);
            File.SetAttributes(locked, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
            using (new FileStream(used, FileMode.Open, FileAccess.Read, FileShare.None))
            using (new FileStream(shared, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                CleanOutcome o = Cleaner.Clean(Item("usertemp"), None, null);
                Check.Same(2, o.InUse, "both open files are left alone, even the one that allows deleting");
                Check.Same(700L, o.Freed, "the read-only file goes");
            }
            Check.That(File.Exists(used) && File.Exists(shared) && !File.Exists(locked), "right files left");
        }

        public static void Links_are_never_followed()
        {
            string photos = FakePc.Dir(@"C\Users\me\Pictures"), photo = FakePc.Put(photos + @"\family.jpg", 5000, 900);
            FakePc.Junction(Env.Temp + @"\link", photos);
            FakePc.Age(Env.Temp + @"\link", 30);
            CleanItem i = Item("usertemp");
            Check.Same(0L, i.Bytes, "a link's contents aren't counted");
            Cleaner.Clean(i, None, null);
            Check.That(File.Exists(photo), "the photo behind the link must survive");
            Check.Same(DeleteResult.Outside, SafeDelete.Item(Env.Temp + @"\link\family.jpg", Native.FinalPath(Env.Temp), false), "a path through a link is refused at the moment of deletion");
            Check.That(File.Exists(photo), "still there");
        }

        public static void A_temp_folder_that_points_at_something_important_is_refused()
        {
            string real = FakePc.Put(Env.LocalAppData + @"\Saves\game.sav", 5000, 900); // LocalAppData also holds RigTune's own folder, which is protected
            Directory.CreateDirectory(Env.DataDir);
            FakePc.Junction(FakePc.Root + @"\C\temp-link", Env.LocalAppData);
            Env.Temp = FakePc.Root + @"\C\temp-link";
            Cleaner.Clean(Item("usertemp"), None, null);
            Check.That(File.Exists(real), "files behind a redirected TEMP must survive");
            foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
                Check.That(!SafeDelete.IsSafeRoot(Environment.GetFolderPath(f)), f + " must be protected");
            foreach (string p in new[] { @"C:\", "C:", @"D:\", @"\\server\share", "", null, @"C:\Users" }) Check.That(!SafeDelete.IsSafeRoot(p), "must be protected: " + p);
        }

        public static void A_temp_setting_that_points_at_an_ordinary_folder_is_not_cleaned()
        {
            string save = FakePc.Put(FakePc.Root + @"\C\Games\save.dat", 100, 900);
            Env.Temp = FakePc.Root + @"\C\Games";
            Check.That(Cleaner.Build().All(i => i.Roots.All(r => r.Path != Env.Temp)), "a folder named Games must not be offered");
            Check.That(File.Exists(save), "kept");
        }

        public static void Long_and_odd_file_names_are_handled()
        {
            string deep = @"\\?\" + Env.Temp;
            for (int i = 0; i < 12; i++) { deep += @"\" + new string('d', 40); Directory.CreateDirectory(deep); }
            foreach (string name in new[] { "file.bin", "trailing dot.", "trailing space ", "\u00fc\u4e2d\ud83d\ude00.tmp" })
            {
                using (FileStream f = File.Create(deep + "\\" + name)) f.Write(new byte[50], 0, 50);
                File.SetCreationTimeUtc(deep + "\\" + name, DateTime.UtcNow.AddDays(-9)); File.SetLastWriteTimeUtc(deep + "\\" + name, DateTime.UtcNow.AddDays(-9));
            }
            CleanOutcome o = Cleaner.Clean(Item("usertemp"), None, null);
            Check.Same(4, o.Files, "all four odd names");
            Check.Same(200L, o.Freed, "bytes");
        }

        public static void Browser_cleaning_keeps_everything_personal()
        {
            string data = Env.LocalAppData + @"\BraveSoftware\Brave-Browser\User Data", p = data + @"\Default";
            foreach (string keep in new[] { p + @"\Cookies", p + @"\Login Data", p + @"\History", p + @"\Bookmarks", p + @"\Extensions\x\1.js", p + @"\Local Storage\leveldb\1.ldb", p + @"\Service Worker\ScriptCache\1", data + @"\Local State" }) FakePc.Put(keep, 10, 500);
            foreach (string junk in new[] { p + @"\Cache\Cache_Data\f_1", p + @"\Code Cache\js\1", p + @"\GPUCache\data_0", data + @"\Profile 2\Cache\Cache_Data\f_2" }) FakePc.Put(junk, 100, 0);
            CleanItem i = Item("browser-brave");
            Check.That(!i.Recommended, "never ticked by default");
            Check.Same(400L, i.Bytes, "measured");
            i.BusyProcess = null; // Brave may be open on the PC running this test
            Check.Same(400L, Cleaner.Clean(i, None, null).Freed, "freed");
            Check.Same(8, Directory.GetFiles(data, "*", SearchOption.AllDirectories).Length, "all eight personal files stay");
        }

        public static void Nothing_is_cleaned_while_its_app_is_open()
        {
            string f = FakePc.Put(Env.RoamingAppData + @"\discord\Cache\1", 100, 0);
            CleanItem i = Item("discord");
            i.BusyProcess = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            Check.That(Check.Throws(() => Cleaner.Clean(i, None, null), "busy app").Contains("Discord"), "names the app");
            Check.That(File.Exists(f), "kept");
        }

        public static void NVIDIA_installers_go_and_its_settings_stay()
        {
            string d = Env.ProgramData + @"\NVIDIA Corporation\Downloader";
            string old = FakePc.Put(d + @"\21e06bd4e7b7f33d1a1f331a49f724e1\driver.exe", 900, 60), recent = FakePc.Put(d + @"\ff75d8c356ec54d7bcf00ee329a735db\new.exe", 900, 3);
            string config = FakePc.Put(d + @"\config\nvapp.json", 5, 60), status = FakePc.Put(d + @"\status.json", 5, 60);
            Cleaner.Clean(Item("nvinstall"), None, null);
            Check.That(!File.Exists(old), "old installer");
            Check.That(File.Exists(recent) && File.Exists(config) && File.Exists(status), "recent installer and settings");
        }

        public static void Windows_old_is_never_ticked_and_goes_completely_when_asked()
        {
            string w = Env.SystemDrive + "Windows.old", outside = FakePc.Put(FakePc.Dir(@"C\Outside") + @"\keep.txt", 10, 900);
            string f = FakePc.Put(w + @"\Users\me\Documents\thesis.docx", 4000, 400); File.SetAttributes(f, FileAttributes.ReadOnly);
            FakePc.Junction(w + @"\Users\me\My Music", FakePc.Root + @"\C\Outside");
            CleanItem i = Item("windowsold");
            Check.That(!i.Recommended && i.Title.Contains("user files") && i.OpenFolder == w, "described as old user files, not ticked");
            Env.IsAdmin = false;
            Check.Throws(() => Cleaner.Clean(i, None, null), "needs administrator");
            Check.That(File.Exists(f), "untouched without rights");
            Env.IsAdmin = true;
            Check.Same(4000L, Cleaner.Clean(i, None, null).Freed, "freed");
            Check.That(!Directory.Exists(w), "the whole folder is gone");
            Check.That(File.Exists(outside), "what its links pointed at is not");
        }

        public static void Stopping_halfway_reports_what_was_freed()
        {
            for (int n = 0; n < 50; n++) FakePc.Put(Env.Temp + @"\f" + n.ToString("00"), 100, 9);
            var stop = new CancellationTokenSource();
            CleanOutcome o = Cleaner.Clean(Item("usertemp"), stop.Token, freed => { if (freed >= 1000) stop.Cancel(); });
            Check.That(o.Stopped, "stopped");
            Check.Same(1000L, o.Freed, "counted up to the stop");
            Check.Same(40, Directory.GetFiles(Env.Temp).Length, "the rest is still there");
        }

        public static void Default_ticks_are_only_safe_things()
        {
            foreach (string dir in new[] { @"\NVIDIA\DXCache", @"\npm-cache\_cacache", @"\Google\Chrome\User Data\Default\Cache", @"\CrashDumps" }) FakePc.Put(Env.LocalAppData + dir + @"\x", 10, 100);
            FakePc.Put(Env.SystemDrive + @"Windows.old\Users\x", 10, 100);
            FakePc.RecycleBin = 5000;
            List<CleanItem> all = Cleaner.Build();
            foreach (CleanItem i in all) Cleaner.Measure(i, None);
            string ticked = string.Join(" ", all.Where(i => i.Recommended).Select(i => i.Id).OrderBy(x => x, StringComparer.Ordinal));
            Check.Same("crash syscrash usertemp wintemp wucache", ticked, "ticked by default");
            CleanItem shaders = all.First(i => i.Id == "shaders");
            shaders.RecommendAbove = 5;
            Cleaner.Measure(shaders, None);
            Check.That(shaders.Recommended, "a huge shader cache becomes a recommendation");
        }

        // ================================================================ startup apps

        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        public static void Startup_apps_switch_off_and_back_like_Task_Manager()
        {
            Reg.Set(Hive.User, Run, "MyApp", "\"C:\\x\\myapp.exe\" --tray", RegistryValueKind.String);
            Reg.Set(Hive.Machine, Run, "Other", @"C:\x\other.exe", RegistryValueKind.String);
            Reg.Set(Hive.Machine, Approved, "Other", new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            string before = FakePc.Dump();
            foreach (StartupItem i in StartupList.Load())
            {
                Check.That(i.Enabled, i.Name + " starts on");
                StartupList.Set(i, false);
                var flag = (byte[])Reg.Get(i.Hive, i.StatePath, i.StateName);
                Check.That(flag.Length == 12 && (flag[0] & 1) == 1 && BitConverter.ToInt64(flag, 4) > 0, i.Name + ": off flag with a time stamp");
                Check.That(Reg.Text(i.Hive, Run, i.StateName) != null, i.Name + ": the entry itself stays");
                Check.That(!StartupList.Load().First(x => x.Id == i.Id).Enabled, i.Name + " reads as off");
            }
            Check.Same(2, Journal.Load().Count, "two to undo");
            foreach (StartupItem i in StartupList.Load()) StartupList.Set(i, true);
            Check.Same(before, FakePc.Dump(), "switching back on restores everything");
            Check.Same(0, Journal.Load().Count, "nothing left to undo");

            foreach (StartupItem i in StartupList.Load()) StartupList.Set(i, false);
            foreach (JournalEntry e in Journal.Load()) TweakEngine.Undo(e);
            Check.Same(before, FakePc.Dump(), "and so does Undo");
        }

        public static void Startup_folder_and_Store_apps()
        {
            string folder = Env.RoamingAppData + @"\Microsoft\Windows\Start Menu\Programs\Startup";
            FakePc.Put(folder + @"\Notes.lnk", 10, 0); FakePc.Put(folder + @"\desktop.ini", 10, 0);
            const string store = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\Contoso.Music_123\MusicStart";
            Reg.Set(Hive.User, store, "State", 2, RegistryValueKind.DWord);
            Reg.Set(Hive.User, store.Replace("Contoso.Music_123", "Gone.App_9"), "State", 2, RegistryValueKind.DWord);
            FakePc.StoreApps["Contoso.Music_123"] = "Contoso Music";
            string before = FakePc.Dump();
            List<StartupItem> list = StartupList.Load();
            Check.Same("Notes, Contoso Music", string.Join(", ", list.Select(i => i.Name)), "both found, leftovers skipped");
            foreach (StartupItem i in list) StartupList.Set(i, false);
            Check.Same(1, Reg.Int(Hive.User, store, "State"), "Store app switched off by the user");
            foreach (JournalEntry e in Journal.Load()) TweakEngine.Undo(e);
            Check.Same(before, FakePc.Dump(), "undo");
        }

        public static void Startup_shortcuts_are_all_followed_when_read_side_by_side()
        {
            string folder = FakePc.Dir(@"C\Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup");
            string here = typeof(Check).Assembly.Location; // exists, and has no digital signature
            for (int i = 0; i < 12; i++) Shortcut(folder + @"\App " + i + ".lnk", i % 2 == 0 ? here : FakePc.Root + @"\gone " + i + ".exe");
            for (int round = 0; round < 5; round++)
            {
                var s = new ScanData();
                Scan.StartupApps(s);
                Check.Same(6, s.Startup.Count(i => i.Missing), "programs that are gone, round " + round);
                Check.Same(6, s.Startup.Count(i => i.Unsigned), "programs without a signature, round " + round);
            }
        }

        static void Shortcut(string link, string target)
        {
            bool made = Sys.OnShellThread(delegate
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic shortcut = shell.CreateShortcut(link);
                shortcut.TargetPath = target;
                shortcut.Save();
                return true;
            }, false);
            Check.That(made && File.Exists(link), "test setup: shortcut was not made");
        }

        public static void A_shell_lookup_that_fails_or_hangs_does_not_stop_the_next_one()
        {
            Check.Same("nothing", Sys.OnShellThread<string>(delegate { throw new InvalidOperationException("made up"); }, "nothing"), "a failure gives the fallback");
            Check.Same("ok", Sys.OnShellThread(() => "ok", "nothing"), "and the next one works");

            int normal = Sys.ShellTimeout;
            var release = new System.Threading.ManualResetEvent(false);
            try
            {
                Sys.ShellTimeout = 300;
                Check.Same("nothing", Sys.OnShellThread(delegate { release.WaitOne(); return "late"; }, "nothing"), "a stuck lookup is given up");
                Sys.ShellTimeout = normal;
                Check.Same("ok", Sys.OnShellThread(() => "ok", "nothing"), "the next one gets a new thread");
            }
            finally { Sys.ShellTimeout = normal; release.Set(); }
        }

        public static void Shared_startup_apps_need_administrator()
        {
            Reg.Set(Hive.Machine, Run, "Shared", @"C:\x\a.exe", RegistryValueKind.String);
            Env.IsAdmin = false;
            StartupItem i = StartupList.Load().Single();
            string before = FakePc.Dump();
            Check.Throws(() => StartupList.Set(i, false), "without administrator");
            Check.Same(before, FakePc.Dump(), "untouched");
            Check.That(i.Enabled, "still shown as on");
        }

        public static void Program_paths_are_read_from_command_lines()
        {
            string spaced = FakePc.Put(FakePc.Root + @"\My App\run me.exe", 1, 0);
            Check.Same(spaced, StartupList.ProgramIn(spaced + " /tray -x"), "unquoted path with spaces");
            Check.Same(spaced, StartupList.ProgramIn("\"" + spaced + "\" --a \"b c\""), "quoted");
            Check.Same(@"C:\gone\app.exe", StartupList.ProgramIn(@"C:\gone\app.exe --x"), "missing program");
            Check.Same(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\a.exe", StartupList.ProgramIn(@"%windir%\a.exe"), "variables");
            Check.Same(null, StartupList.ProgramIn("\""), "nonsense");
        }

        // ================================================================ disk space and findings

        public static void Disk_space_adds_up()
        {
            string d = FakePc.Dir("space");
            const int mb = 1 << 20;
            FakePc.Put(d + @"\games\big.pak", 60 * mb, 1); FakePc.Put(d + @"\games\sub\small.bin", 3 * mb, 1);
            FakePc.Put(d + @"\docs\a.txt", 2 * mb, 1); FakePc.Put(d + @"\tiny\t.txt", 100, 1); FakePc.Put(d + @"\loose.bin", 500, 1);
            FakePc.Junction(d + @"\loop", d);
            var s = new SpaceScan();
            s.Run(d, None);
            Check.Same(65L * mb + 600, s.Root.Size, "total, with the loop ignored");
            Check.Same(5, s.Root.Files, "files");
            Check.Same("games,docs", string.Join(",", s.Root.Folders.Select(f => f.Name)), "largest first, tiny ones folded away");
            Check.Same(d + @"\games\sub", s.Root.Folders[0].Folders[0].FullPath, "paths");
            Check.Same(d + @"\games\big.pak", s.LargestFiles.Single().Path, "large files");
            Check.Same(@"C:\a", new Folder { Name = "a", Parent = new Folder { Name = @"C:\" } }.FullPath, "drive root has one backslash");
        }

        public static void Findings_are_honest()
        {
            var s = new ScanData { Memory = new Native.MemoryStatus { TotalPhys = 16UL << 30, Load = 40 } };
            s.Drives.Add(new Drive { Root = Env.SystemDrive, Total = 1000L << 30, Free = 30L << 30 });
            s.Clean.Add(new CleanItem { Id = "shaders", Title = "Graphics shader cache", Recommended = true, Bytes = 50L << 30 });
            s.Clean.Add(new CleanItem { Id = "recycle", Title = "Recycle Bin", Bytes = 9L << 30 });
            s.Security.Add(new RigTune.Check("Firewall", Level.Good, "On."));
            s.Security.Add(new RigTune.Check("SmartScreen is off", Level.Warn, "x"));
            List<Finding> f = Findings.From(s);
            Check.That(f[0].Level == Level.Bad && f[0].Title.Contains("97% full"), "the full drive comes first: " + f[0].Title);
            Check.That(f[0].Detail.Contains("50.0 GB can be cleaned up"), "only recommended items count: " + f[0].Detail);
            Check.That(f.Any(x => x.Title == "SmartScreen is off"), "warnings show");
            List<string> good = Findings.AlreadyGood(s);
            Check.That(good.Contains("Firewall") && !good.Contains("SmartScreen is off"), "only good things are called good");
            Check.That(!good.Contains("Windows ads and app suggestions are off"), "a setting that is off isn't called good");
            TweakEngine.Set(Catalog.Find("ads"), true);
            Check.That(Findings.AlreadyGood(s).Contains("Windows ads and app suggestions are off"), "and is once it's on");
        }

        public static void Sizes_and_dates_read_well()
        {
            Check.Same("0 bytes", Fmt.Bytes(0), "zero"); Check.Same("1 KB", Fmt.Bytes(1024), "KB"); Check.Same("54.2 GB", Fmt.Bytes((long)(54.2 * (1L << 30))), "GB");
            Check.Same("253 GB", Fmt.Bytes(253L << 30), "large GB"); Check.Same("1.50 TB", Fmt.Bytes(3L << 39), "TB");
            Check.Same("1 file", Fmt.Count(1, "file", "files"), "one"); Check.Same("yesterday", Fmt.Ago(DateTime.Now.AddDays(-1)), "yesterday");
        }
    }
}
