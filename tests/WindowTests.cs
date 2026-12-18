using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RigTune.Ui;

namespace RigTune.Tests
{
    /// <summary>The real window, opened off-screen and used like a person would: only what is visible and enabled can be pressed.</summary>
    sealed class Session : IDisposable
    {
        public readonly MainModel Model = new MainModel();
        public readonly Window Window;
        public bool Closed;

        public Session(string page)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Window = App.Build(Model);
            Window.WindowStartupLocation = WindowStartupLocation.Manual;
            Window.Left = -20000; Window.ShowInTaskbar = false; Window.ShowActivated = false;
            Window.Closed += delegate { Closed = true; };
            Window.Show();
            Task scan = Model.Start(page);
            Until(() => scan.IsCompleted, "the first scan");
            if (scan.IsFaulted) throw scan.Exception.GetBaseException();
        }

        public void Dispose()
        {
            if (Closed) return;
            // Let a rescan or Live boost refresh finish first, so it can't read the next test's made-up PC.
            try { Until(() => Model.NotScanning && !Model.IsBoostReading, "background work"); } catch (Failure) { }
            Window.Close();
            try { Until(() => Closed, "the window to close"); } catch (Failure) { }
        }

        // ---------------------------------------------------------------- waiting

        public static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        public void Until(Func<bool> done, string what)
        {
            var time = Stopwatch.StartNew();
            while (!done())
            {
                if (time.Elapsed.TotalSeconds > 60) throw new Failure("waited too long for " + what + (Model.HasMessage ? ". The window says: " + Model.Message : ""));
                Pump();
                Thread.Sleep(5);
            }
            Pump();
        }

        // ---------------------------------------------------------------- looking

        static IEnumerable<DependencyObject> Walk(DependencyObject o)
        {
            yield return o;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
                foreach (DependencyObject d in Walk(VisualTreeHelper.GetChild(o, i))) yield return d;
        }

        /// <summary>What can be reached: an open dialog covers the rest of the window.</summary>
        public IEnumerable<T> Visible<T>() where T : FrameworkElement
        {
            return Walk(Model.DialogOpen ? (DependencyObject)Window.FindName("DialogLayer") : Window).OfType<T>().Where(e => e.IsVisible);
        }

        public bool Shows(string text) { return Visible<TextBlock>().Any(t => t.Text.Contains(text)); }
        public string AllText { get { return string.Join(" | ", Visible<TextBlock>().Select(t => t.Text).Where(t => t.Length > 1)); } }
        public string Badge(string page) { return Model.Nav.First(n => n.Id == page).Badge; }

        public ToggleButton Switch(string name)
        {
            List<ToggleButton> all = Visible<ToggleButton>().ToList();
            ToggleButton t = all.FirstOrDefault(x => AutomationProperties.GetName(x) == name);
            Check.That(t != null, "no visible switch “" + name + "”. There are: " + string.Join(", ", all.Select(AutomationProperties.GetName)));
            return t;
        }

        // ---------------------------------------------------------------- doing

        public void Go(string label)
        {
            ((ListBox)Window.FindName("NavList")).SelectedItem = Model.Nav.First(n => n.Label == label);
            Pump();
        }

        public void Press(string text) { Press(text, null); }

        /// <summary>Presses a button, in the row with this title when several have the same text.</summary>
        public void Press(string text, string row)
        {
            List<Button> all = Visible<Button>().ToList();
            Button b = all.FirstOrDefault(x => (text.Equals(x.Content) || AutomationProperties.GetName(x) == text) && (row == null || x.DataContext is TextRow && ((TextRow)x.DataContext).Title == row));
            Check.That(b != null, "no visible button “" + text + "”" + (row == null ? "" : " in “" + row + "”") + ". There are: " + string.Join(", ", all.Select(x => x.Content as string ?? AutomationProperties.GetName(x))));
            Check.That(b.IsEnabled, "the button “" + text + "” is greyed out");
            Click(b);
        }

        public void Flip(string name)
        {
            ToggleButton t = Switch(name);
            Check.That(t.IsEnabled, "the switch “" + name + "” is greyed out");
            Click(t);
        }

        public void Escape()
        {
            System.Windows.Input.AccessKeyManager.ProcessKey(PresentationSource.FromVisual(Window), "\x001B", false);
            Pump();
        }

        static void Click(ButtonBase b)
        {
            typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(b, null);
            Pump();
        }
    }

    /// <summary>Whole tasks in the real window, against the fake PC.</summary>
    static class WindowTests
    {
        const string Update = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";

        // ================================================================ settings

        public static void A_switch_changes_Windows_and_Undo_puts_it_back()
        {
            const string name = "Turn off transparency";
            string before = FakePc.Dump();
            using (var s = new Session("tweaks"))
            {
                Check.Same(false, s.Switch(name).IsChecked, "starts off");
                s.Flip(name);
                s.Until(() => s.Badge("undo") == "1", "the change");
                Check.Same(0, Reg.Int(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency"), "the setting in Windows");
                Check.Same(true, s.Switch(name).IsChecked, "the switch shows it");

                s.Go("Undo");
                s.Press("Undo", name);
                s.Until(() => s.Model.HasMessage, "undo");
                Check.Same(before, FakePc.Dump(), "everything is back");
                Check.That(s.Shows("is back to how it was"), "it says so: " + s.AllText);
                Check.That(s.Badge("undo") == null && s.Shows("RigTune hasn't changed any settings"), "the list is empty at once, not after the next scan");
                s.Go("Tweaks");
                Check.Same(false, s.Switch(name).IsChecked, "and the switch is off again");
                s.Until(() => s.Model.NotScanning, "the new scan");
            }
        }

        public static void A_switch_Windows_refuses_snaps_back_and_says_why()
        {
            FakePc.Battery = true;
            string before = FakePc.Dump();
            using (var s = new Session("tweaks"))
            {
                s.Flip("Best performance when plugged in");
                s.Until(() => s.Model.HasMessage, "the reason");
                Check.That(s.Shows("Plug in the charger first"), "the reason: " + s.Model.Message);
                Check.Same(false, s.Switch("Best performance when plugged in").IsChecked, "the switch snapped back");
                Check.Same(before, FakePc.Dump(), "nothing changed");
                s.Press("Dismiss");
                Check.That(!s.Shows("Plug in the charger first"), "the message goes away");
            }
        }

        public static void A_change_that_needs_a_restart_says_so_until_it_is_put_back()
        {
            using (var s = new Session("tweaks"))
            {
                Func<string> status = () => s.Model.TweakGroups.SelectMany(g => g.Rows).First(r => r.Title == "Hardware GPU scheduling").Status;
                Check.Same("Recommended", status(), "at first");
                s.Flip("Hardware GPU scheduling");
                s.Until(() => Journal.Has("hags") && status() != "Recommended", "the change");
                Check.Same("Restart Windows to finish", status(), "after switching on");
                s.Flip("Hardware GPU scheduling");
                s.Until(() => !Journal.Has("hags") && status() != "Restart Windows to finish", "switching back");
                Check.Same("Recommended", status(), "after switching back");
            }
        }

        public static void Startup_apps_can_be_switched_off_and_counted()
        {
            Reg.Set(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Run", "Chat", "\"" + FakePc.Put(FakePc.Root + @"\apps\chat.exe", 10, 0) + "\" --tray", RegistryValueKind.String);
            Reg.Set(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Run", "Gone", @"C:\nowhere\gone.exe", RegistryValueKind.String);
            using (var s = new Session("startup"))
            {
                Check.That(s.Shows("1 app starts when you sign in"), "only the one that exists counts: " + s.AllText);
                Check.That(s.Shows("The program is gone from this PC"), "the leftover is explained");
                s.Flip("Chat");
                s.Until(() => s.Badge("undo") == "1", "the change");
                Check.That(s.Shows("0 apps start when you sign in"), "the count follows: " + s.AllText);
                Check.That(Reg.Text(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Run", "Chat") != null, "the entry itself stays");
            }
        }

        public static void A_change_made_during_a_scan_still_shows_afterwards()
        {
            Reg.Set(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Run", "Chat", FakePc.Put(FakePc.Root + @"\apps\chat.exe", 10, 0), RegistryValueKind.String);
            Func<long> real = Sys.RecycleBinBytes;
            var read = new ManualResetEvent(false);
            try
            {
                using (var s = new Session("startup"))
                {
                    Sys.RecycleBinBytes = () => { read.WaitOne(20000); return 0; }; // holds the scan open
                    Task scan = s.Model.ScanAsync();
                    Thread.Sleep(2500); // by now the scan has read Chat as "on"
                    s.Flip("Chat");
                    s.Until(() => s.Badge("undo") == "1", "the change");
                    read.Set();
                    s.Until(() => scan.IsCompleted && s.Model.NotScanning, "the scan");
                    Check.Same(false, s.Switch("Chat").IsChecked, "the older answer must not win");
                }
            }
            finally { Sys.RecycleBinBytes = real; }
        }

        public static void The_overview_follows_changes_on_other_pages()
        {
            foreach (Tweak t in Catalog.All.Where(t => t.Recommended && t.Id != "ads" && t.Unavailable() == null)) TweakEngine.Set(t, true);
            using (var s = new Session("overview"))
            {
                Check.That(s.Shows("1 recommended setting is off"), "at first: " + s.AllText);
                s.Go("Tweaks");
                s.Flip("Turn off ads and app suggestions");
                s.Until(() => Journal.Has("ads") && s.Switch("Turn off ads and app suggestions").IsChecked == true, "the change");
                s.Go("Overview");
                Check.That(!s.Shows("recommended setting is off") && s.Shows("Windows ads and app suggestions are off"), "without a new scan: " + s.AllText);
            }
        }

        // ================================================================ optimize

        public static void Optimize_shows_its_plan_first_and_Undo_everything_reverses_the_settings()
        {
            string old = FakePc.Put(Env.Temp + @"\old.tmp", 3 << 20, 9), fresh = FakePc.Put(Env.Temp + @"\fresh.tmp", 100, 0), photo = FakePc.Put(Env.UserProfile + @"\Pictures\photo.jpg", 100, 900);
            string before = FakePc.Dump();
            using (var s = new Session("overview"))
            {
                s.Press("Optimize now…");
                Check.Same("Optimize this PC?", s.Model.DialogTitle, "it asks first");
                Check.That(s.Shows("Temporary files") && s.Shows("Turn off ads and app suggestions"), "the plan lists files and settings: " + s.AllText);
                Check.That(s.Shows("but not the deleted files"), "and says what can't be undone");
                s.Press("Cancel");
                Check.That(!s.Model.DialogOpen && File.Exists(old) && FakePc.Dump() == before, "Cancel changes nothing");

                s.Press("Optimize now…");
                s.Press("Optimize");
                s.Until(() => !s.Model.DialogBusy, "the work");
                Check.That(s.Model.DialogTitle.StartsWith("Freed 3 MB and changed ", StringComparison.Ordinal), "the result: " + s.Model.DialogTitle);
                string bad = string.Join("; ", s.Model.DialogLines.Where(l => l.Kind != "Good").Select(l => l.Title + " " + l.Detail));
                Check.Same("", bad, "every step worked");
                Check.That(!File.Exists(old) && File.Exists(fresh) && File.Exists(photo), "the old temporary file went, the rest stayed");
                Check.That(Catalog.All.Where(t => t.Recommended && t.Unavailable() == null).All(t => t.IsOn()), "every recommended setting is on");
                Check.That(Catalog.All.Where(t => !t.Recommended && !t.SecurityFix).All(t => !Journal.Has(t.Id)), "and no others were touched");

                s.Press("Done");
                s.Until(() => s.Model.NotScanning, "the new scan");
                s.Press("Optimize now…");
                Check.Same("Nothing to do", s.Model.DialogTitle, "the second time");
                s.Press("Close");

                s.Go("Undo");
                s.Press("Undo everything…");
                s.Press("Undo everything");
                s.Until(() => Journal.Load().Count == 0 && s.Model.NotScanning, "undo");
                Check.Same(before, FakePc.Dump(), "all settings are back");
                Check.That(s.Shows("RigTune hasn't changed any settings"), "the page is empty again");
            }
        }

        public static void Without_administrator_rights_the_rest_is_left_for_later()
        {
            Env.IsAdmin = false;
            string mine = FakePc.Put(Env.Temp + @"\old.tmp", 5000, 9), windows = FakePc.Put(Env.Windows + @"\Temp\old.tmp", 5000, 9);
            using (var s = new Session("tweaks"))
            {
                Check.That(!s.Switch("Hardware GPU scheduling").IsEnabled && s.Shows("Needs administrator"), "administrator switches are greyed out");
                s.Go("Overview");
                s.Press("Optimize now…");
                Check.That(s.Shows("administrator rights"), "the plan says what is left out");
                s.Press("Optimize");
                s.Until(() => !s.Model.DialogBusy, "the work");
                Check.That(!File.Exists(mine) && File.Exists(windows), "only this account's files");
                Check.Same(null, Reg.Get(Hive.Machine, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled"), "no machine setting changed");
                Check.That(s.Shows("Skipped, because they need administrator rights"), "and the result says so");
                s.Press("Done");
                s.Until(() => s.Model.NotScanning, "the new scan");

                s.Press("Optimize now…");
                Check.Same("Administrator rights needed", s.Model.DialogTitle, "only administrator steps are left");
                FakePc.SayNoToElevation = true;
                s.Press("Restart as administrator");
                Check.That(!s.Closed, "saying no to Windows keeps the window open");
                FakePc.SayNoToElevation = false;
                s.Press("Optimize now…");
                s.Press("Restart as administrator");
                Check.Same("admin|--restart --from " + Env.Sid + " --page optimize", FakePc.Opened.Last(), "it restarts with the same job");
                Check.That(s.Closed, "and the old window closes");
            }

            Env.IsAdmin = true;
            using (var s = new Session("optimize"))
            {
                Check.Same("Optimize this PC?", s.Model.DialogTitle, "after restarting, it asks again before doing anything");
                Check.That(File.Exists(windows), "nothing was deleted yet");
            }
        }

        public static void In_a_private_copy_nothing_can_be_changed()
        {
            FakePc.PrivateCopy = true;
            string old = FakePc.Put(Env.Temp + @"\old.tmp", 5000, 9);
            Reg.Set(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Run", "Chat", FakePc.Put(FakePc.Root + @"\apps\chat.exe", 10, 0), RegistryValueKind.String);
            string before = FakePc.Dump();
            using (var s = new Session("overview"))
            {
                Check.That(s.Shows("private copy of your settings"), "the banner explains it");
                s.Press("Optimize now…");
                Check.Same("Reopen RigTune first", s.Model.DialogTitle, "instead of pretending");
                s.Press("Cancel");
                foreach (string page in new[] { "Clean up", "Startup apps", "Tweaks" })
                {
                    s.Go(page);
                    List<ToggleButton> all = s.Visible<ToggleButton>().ToList();
                    Check.That(all.Count > 0 && all.All(t => !t.IsEnabled), page + ": every switch is greyed out");
                }
                s.Go("Clean up");
                Check.That(!((Button)s.Window.FindName("CleanButton")).IsEnabled, "nothing can be deleted");
                s.Go("Security check");
                Check.That(s.Visible<Button>().Where(b => Equals(b.Content, "Turn off AutoPlay")).All(b => !b.IsEnabled), "security fixes are greyed out");
                s.Press("Reopen normally");
                Check.Same("desktop|--restart --page security", FakePc.Opened.Last(), "it reopens on the same page");
                Check.That(s.Closed, "and the old window closes");
            }
            Check.That(File.Exists(old) && FakePc.Dump() == before, "nothing changed");
        }

        // ================================================================ clean up

        public static void Clean_up_deletes_what_is_ticked_and_nothing_else()
        {
            string temp = FakePc.Put(Env.Temp + @"\old.tmp", 5000, 9), npm = FakePc.Put(Env.LocalAppData + @"\npm-cache\_cacache\x", 7168, 0);
            using (var s = new Session("clean"))
            {
                Check.Same(true, s.Switch("Temporary files").IsChecked, "recommended things start ticked");
                Check.Same(false, s.Switch("Developer package caches").IsChecked, "the others don't");
                s.Flip("Temporary files");
                Check.That(s.Shows("Nothing ticked") && !((Button)s.Window.FindName("CleanButton")).IsEnabled, "with nothing ticked the button is greyed out");
                s.Flip("Developer package caches");
                Check.That(s.Shows("1 item ticked, 7 KB"), "the total follows the ticks: " + s.AllText);
                s.Press("Delete ticked items…");
                Check.That(s.Model.DialogTitle == "Delete 7 KB?" && s.Shows("Undo can't bring them back"), "it warns first");
                Check.That(File.Exists(npm), "and hasn't deleted anything yet");
                s.Press("Delete");
                s.Until(() => !s.Model.DialogBusy, "cleaning");
                Check.Same("Freed 7 KB", s.Model.DialogTitle, "the result");
                Check.That(File.Exists(temp) && !File.Exists(npm), "only the ticked item went");
                s.Press("Done");
                s.Until(() => s.Model.NotScanning, "the new scan");
                Check.That(!s.Shows("Developer package caches"), "and it's gone from the list");
            }
        }

        static void ManyFiles() { for (int n = 0; n < 2500; n++) FakePc.Put(Env.Temp + @"\f" + n, 1000, 9); }

        public static void Stop_keeps_the_rest_and_says_so()
        {
            ManyFiles();
            using (var s = new Session("clean"))
            {
                s.Press("Delete ticked items…");
                s.Press("Delete");
                Check.That(s.Model.DialogBusy, "it is working");
                s.Press("Stop");
                s.Until(() => !s.Model.DialogBusy, "stopping");
                Check.That(s.Shows("You stopped it partway."), "it says so: " + s.AllText);
                Check.That(Directory.GetFiles(Env.Temp).Length > 0, "the rest is still there");
            }
        }

        public static void Closing_the_window_while_deleting_stops_first()
        {
            ManyFiles();
            using (var s = new Session("clean"))
            {
                s.Press("Delete ticked items…");
                s.Press("Delete");
                s.Window.Close();
                Check.That(!s.Closed, "it finishes the file it is on");
                s.Until(() => s.Closed, "the window to close by itself");
                int left = Directory.GetFiles(Env.Temp).Length;
                Thread.Sleep(300);
                Check.That(left > 0 && left == Directory.GetFiles(Env.Temp).Length, "nothing is deleted behind your back: " + left);
            }
        }

        // ================================================================ security

        public static void A_security_fix_asks_first_and_can_be_undone()
        {
            Reg.Set(Hive.Machine, Update, "WUServer", "http://127.0.0.1", RegistryValueKind.String);
            Reg.Set(Hive.Machine, Update + @"\AU", "NoAutoUpdate", 1, RegistryValueKind.DWord);
            string before = FakePc.Dump();
            using (var s = new Session("security"))
            {
                s.Press("Allow updates");
                Check.That(s.Shows("Restart Windows afterwards"), "it says what is needed: " + s.AllText);
                s.Press("Cancel");
                Check.Same(before, FakePc.Dump(), "Cancel changes nothing");
                s.Press("Allow updates");
                s.Press("Allow updates");
                s.Until(() => s.Model.HasMessage && !s.Shows("Windows Update is blocked"), "the fix");
                Check.Same(null, Reg.Get(Hive.Machine, Update, "WUServer"), "the block is gone");

                TextRow row = s.Model.SecurityRows.First(r => r.ActionText == "Undo");
                s.Press("Undo", row.Title);
                Check.That(s.Shows("less safe setting"), "undoing a security fix warns: " + s.AllText);
                s.Press("Undo");
                s.Until(() => s.Shows("Windows Update is blocked"), "undo");
                Check.Same(before, FakePc.Dump(), "everything is back");
            }
        }

        // ================================================================ disk space

        public static void Disk_space_opens_folders_and_finds_large_files()
        {
            const int mb = 1 << 20;
            FakePc.Put(Env.UserProfile + @"\Videos\trip\film.mp4", 60 * mb, 3); FakePc.Put(Env.UserProfile + @"\Music\song.mp3", 5 * mb, 3);
            using (var s = new Session("space"))
            {
                Check.That(s.Shows("Pick a drive or folder"), "starts empty");
                s.Press("Your files");
                s.Until(() => s.Model.HasSpace, "reading the folder");
                Check.Same("Videos,Music", string.Join(",", s.Model.SpaceRows.Select(r => r.Title).Where(t => t != "Everything smaller")), "largest first");
                s.Press("Videos");
                s.Press("trip");
                Check.Same("film.mp4", s.Model.SpaceRows.Single().Title, "two folders down");
                Check.Same(3, s.Model.Crumbs.Count, "the path above it");
                s.Press("Show film.mp4 in File Explorer");
                Check.That(FakePc.Opened.Last().EndsWith(@"explorer.exe|/select,""" + Env.UserProfile + @"\Videos\trip\film.mp4""", StringComparison.OrdinalIgnoreCase), "opens File Explorer on it: " + FakePc.Opened.Last());
                s.Press(s.Model.Crumbs[0].Title);
                Check.That(s.Shows("Music"), "back at the top");
                s.Press("Show largest files");
                Check.Same("film.mp4", s.Model.SpaceRows.Single().Title, "only files over 50 MB");
                s.Press("Show folders");
                Check.That(s.Shows("Music"), "and back to folders");
            }
        }

        // ================================================================ the window itself

        class Trap : TraceListener
        {
            public readonly List<string> Lines = new List<string>();
            public override void Write(string message) { }
            public override void WriteLine(string message) { Lines.Add(message); }
        }

        public static void Every_page_is_complete_and_usable_by_screen_readers()
        {
            FakePc.Put(Env.Temp + @"\old.tmp", 5000, 9); FakePc.Put(Env.UserProfile + @"\Music\song.mp3", 5 << 20, 3); FakePc.Put(Env.LocalAppData + @"\npm-cache\_cacache\x", 7000, 0);
            Reg.Set(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Run", "Chat", FakePc.Put(FakePc.Root + @"\apps\chat.exe", 10, 0), RegistryValueKind.String);
            TweakEngine.Set(Catalog.Find("ads"), true);
            var trap = new Trap();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            PresentationTraceSources.DataBindingSource.Listeners.Add(trap);
            try
            {
                using (var s = new Session("overview"))
                {
                    Task space = s.Model.ScanSpaceAsync(Env.UserProfile);
                    s.Until(() => space.IsCompleted, "disk space");
                    foreach (NavItem page in s.Model.Nav)
                    {
                        s.Go(page.Label);
                        Check.That(s.Visible<TextBlock>().Count() > 12, page.Label + " looks empty");
                        foreach (ButtonBase b in s.Visible<ButtonBase>().Where(b => b.Focusable))
                            Check.That(b.Content is string && ((string)b.Content).Length > 0 || AutomationProperties.GetName(b).Length > 0, page.Label + ": a button has no name");
                        foreach (TextBlock t in s.Visible<TextBlock>())
                            Check.That(!t.Text.Contains("RigTune.") && !t.Text.Contains("{"), page.Label + " shows something meant for programmers: " + t.Text);
                    }
                    s.Go("Overview");
                    s.Press("Optimize now…");
                    Check.That(s.Visible<Button>().All(b => b.Content is string), "dialog buttons have names");
                }
                Check.Same("", string.Join("\n", trap.Lines.Distinct()), "no broken bindings");
            }
            finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(trap); }
        }

        public static void Escape_cancels_a_question_and_does_nothing_else()
        {
            string npm = FakePc.Put(Env.LocalAppData + @"\npm-cache\_cacache\x", 7168, 0);
            using (var s = new Session("clean"))
            {
                s.Escape();
                Check.That(!s.Closed && !s.Model.DialogOpen, "without a question open, nothing happens");
                s.Flip("Developer package caches");
                s.Press("Delete ticked items…");
                s.Escape();
                Check.That(!s.Model.DialogOpen && File.Exists(npm), "Escape means no");
                Check.Same(true, s.Switch("Developer package caches").IsChecked, "the ticks stay");
            }
        }

        public static void A_scan_part_that_fails_is_named_and_the_rest_still_shows()
        {
            Func<long> real = Sys.RecycleBinBytes;
            Sys.RecycleBinBytes = () => { throw new InvalidOperationException("test"); };
            try
            {
                using (var s = new Session("tweaks"))
                {
                    Check.That(s.Shows("RigTune couldn't check files to clean"), "it says what is missing: " + s.Model.Message);
                    Check.That(s.Shows("Game Mode"), "the rest still shows");
                }
            }
            finally { Sys.RecycleBinBytes = real; }
        }

        // ================================================================ live boost

        public static void Live_boost_controls_timer_standby_and_resumes_all_on_close()
        {
            using (var s = new Session("boost"))
            {
                Check.Same(15.625, FakePc.TimerMs, "starts at Windows default");
                s.Flip("Lock system timer at 0.5 ms");
                Check.Same(0.5, FakePc.TimerMs, "timer locks at 0.5 ms");
                Check.That(s.Shows("0.5 ms resolution"), "UI updates resolution readout");

                s.Press("Purge standby RAM");
                Check.That(FakePc.StandbyBytes < (100L << 20), "standby cache cleared");

                Check.That(s.Shows("brave  (2)") && s.Shows("Discord") && !s.Shows("dwm"), "lists background hogs and hides protected system processes");
                s.Press("Pause common hogs");
                Check.That(FakePc.FrozenPids.Contains(9101) && FakePc.FrozenPids.Contains(9102) && FakePc.FrozenPids.Contains(9201), "all target hogs suspended");
                Check.That(s.Shows("2 apps are paused"), "UI counts frozen apps");
            }
            // Session.Dispose closes the window -> Live Boost must unlock timer & resume every frozen PID
            Check.Same(15.625, FakePc.TimerMs, "timer released automatically when window closes");
            Check.Same(0, FakePc.FrozenPids.Count, "all frozen apps resumed automatically on close");
        }
    }
}
