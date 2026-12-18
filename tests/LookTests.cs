using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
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
    /// <summary>How the window looks and moves: springs, switches, the page marker, the ring and the Settings page.</summary>
    static class LookTests
    {
        const double Frame = 1 / 60.0;

        static void Settle()
        {
            for (int i = 0; i < 3000 && Spring.Moving > 0; i++) Spring.Step(Frame);
            Session.Pump();
            for (int i = 0; i < 3000 && Spring.Moving > 0; i++) Spring.Step(Frame);
        }

        // ================================================================ springs

        public static void A_spring_lands_exactly_on_its_goal_and_then_stops_running()
        {
            Spring.Enabled = true;
            double seen = 0;
            var t = new Tween(v => seen = v);
            t.To(100, 0.3, 0.7);
            Check.That(t.IsMoving, "it starts moving");
            Spring.Step(Frame);
            Check.That(seen > 0 && seen < 100, "after one frame it's on the way: " + seen);
            Settle();
            Check.Same(100.0, seen, "it lands exactly on the goal");
            Check.Same(0, Spring.Moving, "nothing is left running, so an idle window costs nothing");
        }

        public static void A_new_goal_halfway_carries_on_smoothly_instead_of_jumping()
        {
            Spring.Enabled = true;
            var t = new Tween(null);
            t.To(100, 0.5, 1);
            for (int i = 0; i < 8; i++) Spring.Step(Frame);
            double before = t.Value;
            t.To(0, 0.5, 1);
            Check.Same(before, t.Value, "a new goal doesn't move it by itself");
            Spring.Step(Frame);
            Check.That(t.Value > before, "it keeps its speed for a moment before turning round: " + before + " then " + t.Value);
            Settle();
            Check.Same(0.0, t.Value, "and then settles on the new goal");
        }

        public static void With_animations_off_every_change_lands_at_once()
        {
            Spring.Enabled = false;
            try
            {
                var t = new Tween(null);
                t.To(42, 0.5, 1);
                Check.Same(42.0, t.Value, "no movement");
                Check.That(!t.IsMoving, "nothing to run");
            }
            finally { Spring.Enabled = true; }
        }

        // ================================================================ the window

        public static void A_switch_shows_its_state_and_its_knob_springs_across()
        {
            const string name = "Turn off transparency";
            using (var s = new Session("tweaks"))
            {
                Spring.Enabled = true;
                ToggleButton sw = s.Switch(name);
                var knob = (FrameworkElement)sw.Template.FindName("knob", sw);
                var fill = (UIElement)sw.Template.FindName("onFill", sw);
                Check.Same(4.0, knob.Margin.Left, "off: the knob is on the left");
                Check.Same(0.0, fill.Opacity, "off: no colour");

                s.Flip(name);
                s.Until(() => s.Badge("undo") == "1", "the change");
                sw = s.Switch(name);
                knob = (FrameworkElement)sw.Template.FindName("knob", sw);
                Settle();
                Check.Same(24.0, knob.Margin.Left, "on: the knob is on the right");
                var move = ((TransformGroup)knob.RenderTransform).Children.OfType<TranslateTransform>().First();
                Check.Same(0.0, move.X, "and the spring has brought it all the way");
                Check.Same(1.0, ((UIElement)sw.Template.FindName("onFill", sw)).Opacity, "on: the accent colour shows");
                s.Until(() => s.Model.NotScanning, "the scan");
            }
        }

        public static void The_page_marker_follows_the_page()
        {
            using (var s = new Session("overview"))
            {
                Spring.Enabled = true;
                s.Go("Security check");
                Settle();
                var list = (ListBox)s.Window.FindName("NavList");
                var layer = (FrameworkElement)s.Window.FindName("NavPillLayer");
                var pill = (FrameworkElement)s.Window.FindName("NavPill");
                var item = (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem);
                double want = item.TranslatePoint(new Point(0, item.ActualHeight / 2), layer).Y;
                double got = Canvas.GetTop(pill) + pill.Height / 2;
                Check.That(Math.Abs(want - got) < 1, "the marker sits beside Security check: " + got + " vs " + want);
                Check.Same(16.0, pill.Height, "and it's back to its size after stretching on the way");
            }
        }

        public static void The_ring_counts_the_recommended_settings_that_are_on()
        {
            TweakEngine.Set(Catalog.Find("ads"), true);
            using (var s = new Session("overview"))
            {
                Spring.Enabled = true;
                Settle();
                Check.That(s.Model.RingReady && s.Model.RingTotal > 0, "there's something to count");
                Check.That(s.Model.RingOn >= 1 && s.Model.RingOn <= s.Model.RingTotal, "the one RigTune turned on counts: " + s.Model.RingOn);
                Check.Same(s.Model.RingOn.ToString(), ((TextBlock)s.Window.FindName("RingCount")).Text, "the number rolls to the count");
                Check.That(s.Shows("/" + s.Model.RingTotal), "out of how many: " + s.AllText);
            }
        }

        public static void Reading_settings_never_freezes_the_window()
        {
            Dispatcher window = Dispatcher.CurrentDispatcher;
            int onWindow = 0;
            Func<string, string, int> power = Sys.ReadPowerAc;
            Func<string, int> fsutil = Sys.FsutilBehavior;
            Sys.ReadPowerAc = (a, b) => { if (window.CheckAccess()) Interlocked.Increment(ref onWindow); return power(a, b); };
            Sys.FsutilBehavior = k => { if (window.CheckAccess()) Interlocked.Increment(ref onWindow); return fsutil(k); };
            using (var s = new Session("overview"))
            {
                foreach (NavItem page in s.Model.Nav) s.Go(page.Label);
                s.Go("Overview");
                s.Press("Optimize now…");
                s.Escape();
            }
            Check.Same(0, onWindow, "Windows tools are only asked on a background thread");
        }

        // ================================================================ settings page

        public static void Animations_can_be_switched_off_and_it_is_remembered()
        {
            using (var s = new Session("settings"))
            {
                Check.Same(true, s.Switch("Animations").IsChecked, "on at first");
                s.Flip("Animations");
                Check.That(!Prefs.Animations && !Spring.Enabled, "off now");
                Check.That(File.ReadAllText(Path.Combine(Env.DataDir, "settings.txt")).Contains("animations=0"), "saved");
            }
            Prefs.Load();
            Check.That(!Prefs.Animations, "still off next time");
            Prefs.Animations = true;
            Spring.Enabled = true;
            Prefs.Save();
        }

        public static void Picking_an_accent_colour_repaints_the_window_and_is_remembered()
        {
            // Windows' accent palette: seven tones, lightest first. Light mode uses the fifth.
            var palette = new byte[32];
            for (int i = 0; i < 7; i++) { palette[i * 4] = (byte)(0x10 * i); palette[i * 4 + 1] = 0x34; palette[i * 4 + 2] = 0x56; palette[i * 4 + 3] = 0xFF; }
            Reg.Set(Hive.User, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", palette, RegistryValueKind.Binary);
            try
            {
                using (var s = new Session("settings"))
                {
                    Func<Color> accent = () => ((SolidColorBrush)s.Window.Resources["Accent"]).Color;
                    Color first = accent();
                    Pick(s, "Teal");
                    Check.That(accent() != first, "the colour changed");
                    Check.That(File.ReadAllText(Path.Combine(Env.DataDir, "settings.txt")).Contains("accent=teal"), "saved");

                    Pick(s, "Windows accent colour");
                    Check.Same(Color.FromRgb(0x40, 0x34, 0x56), accent(), "Windows' own accent, in the tone Fluent uses on light");
                    Check.Same(true, s.Visible<RadioButton>().First(r => AutomationProperties.GetName(r) == "Windows accent colour").IsChecked, "and it shows as picked");
                }
            }
            finally
            {
                Prefs.Accent = "rigtune";
                Prefs.Save();
            }
        }

        static void Pick(Session s, string name)
        {
            RadioButton r = s.Visible<RadioButton>().FirstOrDefault(x => AutomationProperties.GetName(x) == name);
            Check.That(r != null, "no colour called " + name);
            typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(r, null);
            Session.Pump();
        }
    }
}
