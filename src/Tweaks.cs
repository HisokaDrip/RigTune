using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;

namespace RigTune
{
    /// <summary>A failure with a message written for the person using the app.</summary>
    class TweakException : Exception
    {
        public TweakException(string message) : base(message) { }
    }

    abstract class Tweak
    {
        public string Id, Title, What, Cost = "", Group, Area;
        public string Done;   // how it reads once it is set
        public string After;  // "restart" or "sign out" when Windows needs that to finish
        public bool NeedsAdmin, Recommended;
        public bool UserScope = true;

        /// <summary>Security settings can be switched on here, but only switched off again by undoing RigTune's own change.</summary>
        public bool SecurityFix;
        public string FixLabel;

        /// <summary>Turning it on weakens a Windows protection: only on its own switch, after a warning, never in a preset.</summary>
        public bool Weakens;

        /// <summary>Why this PC can't use the setting, or null when it can.</summary>
        public virtual string Unavailable() { return null; }
        public abstract bool IsOn();
        public abstract void Snapshot(JournalEntry entry);
        public abstract void TurnOn();
        public abstract void TurnOff();
        public abstract void Restore(JournalEntry entry);

        /// <summary>True when a saved change still waits for a restart.</summary>
        public virtual bool WaitsForRestart() { return false; }

        /// <summary>Worth turning on here: recommended, and not at odds with a stronger recommended setting.</summary>
        public virtual bool Suggested { get { return Recommended; } }

        /// <summary>What else changes when this goes on, or null. Quick enough for the window's thread.</summary>
        public virtual string AlsoChanges() { return null; }

        /// <summary>Why the setting has no effect although it is set, or null.</summary>
        public virtual string HeldBack() { return null; }
    }

    /// <summary>
    /// Windows' power mode (Settings, System, Power). A mode sits on top of the Balanced plan and replaces the plan's value
    /// for every setting it defines. So Best performance can undo stronger values in the plan, such as unparked cores.
    /// </summary>
    static class PowerMode
    {
        /// <summary>The plugged-in mode that decides anything right now. Windows only uses modes with the Balanced plan.</summary>
        public static Guid InForce() { return Sys.PowerPlan() == Native.PlanBalanced ? Sys.PluggedInMode() : Guid.Empty; }

        public static void Set(Guid mode, string onBattery)
        {
            if (Sys.PluggedInMode() == mode) return;
            if (Sys.OnBattery()) throw new TweakException(onBattery);
            Sys.SetPowerMode(mode);
        }

        /// <summary>True when Best performance would replace the values of any of these settings with other ones.</summary>
        public static bool BestOverrides(IEnumerable<Tweak> settings)
        {
            return settings.OfType<PowerCfgTweak>().Any(t => t.OverriddenBy(Native.OverlayBestPerformance) && Known.Unavailable(t) == null);
        }

        /// <summary>
        /// Puts an earlier mode back. If it would override another setting RigTune turned on, that setting's undo entry
        /// takes over the job, so the mode comes back once nothing depends on it being out of the way.
        /// </summary>
        public static void PutBack(Guid was, string forId)
        {
            PowerCfgTweak holder = Catalog.All.OfType<PowerCfgTweak>().FirstOrDefault(t => t.Id != forId && t.OverriddenBy(was) && Journal.Has(t.Id) && t.OnInPlan());
            if (holder == null)
            {
                Set(was, "Plug in the charger first. Undoing this also changes the plugged-in power mode.");
                return;
            }
            JournalEntry entry = Journal.Find(holder.Id);
            entry.Extra[PowerCfgTweak.ModeWas] = was.ToString();
            Journal.Update(entry);
        }
    }

    class RegSetting
    {
        public Hive Hive;
        public string Path, Name;
        public RegistryValueKind Kind = RegistryValueKind.DWord;
        public object On;             // null: the value should be absent
        public object Off;            // null: remove the value to get the Windows default
        public bool MissingIsOn;
        public Func<object, bool> Ok; // overrides the plain comparison

        public bool IsOn()
        {
            object now = Reg.Get(Hive, Path, Name);
            if (Ok != null) return Ok(now);
            if (now == null) return On == null || MissingIsOn;
            return On != null && Equals(now, On);
        }
    }

    class RegTweak : Tweak
    {
        public List<RegSetting> Settings = new List<RegSetting>();

        public RegTweak Add(Hive hive, string path, string name, object on, object off)
        {
            Settings.Add(new RegSetting { Hive = hive, Path = path, Name = name, On = on, Off = off });
            return this;
        }

        public RegTweak Add(RegSetting setting) { Settings.Add(setting); return this; }

        public override bool IsOn() { return Settings.All(s => s.IsOn()); }

        public override void Snapshot(JournalEntry entry)
        {
            foreach (RegSetting s in Settings) entry.Values.Add(RegSnapshot.Take(s.Hive, s.Path, s.Name));
        }

        public override void TurnOn()
        {
            foreach (RegSetting s in Settings)
            {
                if (s.IsOn()) continue;
                if (s.On == null) Reg.Delete(s.Hive, s.Path, s.Name);
                else Reg.Set(s.Hive, s.Path, s.Name, s.On, s.Kind);
            }
        }

        public override void TurnOff()
        {
            foreach (RegSetting s in Settings)
            {
                if (s.Off == null) Reg.Delete(s.Hive, s.Path, s.Name);
                else Reg.Set(s.Hive, s.Path, s.Name, s.Off, s.Kind);
            }
        }

        public override void Restore(JournalEntry entry)
        {
            // The undo file sits in a folder any program can write to, and RigTune may be running as
            // administrator. Only put back values this setting actually owns.
            foreach (RegSnapshot v in entry.Values)
                if (Settings.Any(s => s.Hive == v.Hive && Same(s.Path, v.Path) && Same(s.Name, v.Name)))
                    v.Restore();
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    /// <summary>Hardware GPU scheduling: the registry holds the choice, the driver says what is running.</summary>
    class GpuSchedulingTweak : RegTweak
    {
        const string Drivers = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";

        public GpuSchedulingTweak() { Add(Hive.Machine, Drivers, "HwSchMode", 2, 1); }

        public override string Unavailable() { return (Sys.GpuScheduling() & 1) == 0 ? "Not supported by this graphics card or driver" : null; }
        public override bool IsOn()
        {
            int? mode = Reg.Int(Hive.Machine, Drivers, "HwSchMode");
            return mode.HasValue ? mode.Value == 2 : (Sys.GpuScheduling() & 2) != 0;
        }
        public override bool WaitsForRestart() { return IsOn() != ((Sys.GpuScheduling() & 2) != 0); }
    }

    /// <summary>One switch inside a "Name=1;Other=0;" text value. The other switches are left alone.</summary>
    class DxSwitchTweak : RegTweak
    {
        const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences", Value = "DirectXUserGlobalSettings";
        readonly string sw;

        public DxSwitchTweak(string switchName)
        {
            sw = switchName;
            Settings.Add(new RegSetting { Hive = Hive.User, Path = Key, Name = Value, Kind = RegistryValueKind.String });
        }

        static List<string> Parts()
        {
            return (Reg.Text(Hive.User, Key, Value) ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        void Write(string state)
        {
            List<string> parts = Parts();
            int at = parts.FindIndex(p => p.StartsWith(sw + "=", StringComparison.OrdinalIgnoreCase));
            if (at >= 0) parts[at] = sw + "=" + state; else parts.Add(sw + "=" + state);
            Reg.Set(Hive.User, Key, Value, string.Join(";", parts) + ";", RegistryValueKind.String);
        }

        public override bool IsOn() { return Parts().Any(p => p.Equals(sw + "=1", StringComparison.OrdinalIgnoreCase)); }
        public override void TurnOn() { Write("1"); }
        public override void TurnOff() { Write("0"); }
    }

    class WindowedGamesTweak : DxSwitchTweak
    {
        public WindowedGamesTweak() : base("SwapEffectUpgradeEnable") { }
    }

    class PowerModeTweak : Tweak
    {
        static readonly Guid Ultimate = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61");

        public override string Unavailable()
        {
            Guid plan = Sys.PowerPlan();
            if (plan == Native.PlanBalanced || plan == Guid.Empty)
            {
                if (IsOn()) return null;
                int stronger = Catalog.All.OfType<PowerCfgTweak>().Count(t => t.OverriddenBy(Native.OverlayBestPerformance) && t.OnInPlan());
                return stronger == 0 ? null : "Would override " + Fmt.Count(stronger, "stronger setting", "stronger settings");
            }
            return plan == Native.PlanHighPerformance || plan == Ultimate
                ? "Already using a high performance power plan" : "This PC uses its own power plan";
        }
        public override bool IsOn() { return Sys.PluggedInMode() == Native.OverlayBestPerformance; }

        /// <summary>Not where it would weaken the recommended processor settings. Those do more.</summary>
        public override bool Suggested { get { return Recommended && !PowerMode.BestOverrides(Catalog.All.Where(t => t.Recommended)); } }

        public override void Snapshot(JournalEntry entry) { entry.Extra["mode"] = Sys.PluggedInMode().ToString(); }
        public override void TurnOn() { Set(Native.OverlayBestPerformance); }
        public override void TurnOff() { Set(Guid.Empty); }
        public override void Restore(JournalEntry entry)
        {
            string saved; Guid mode;
            if (!entry.Extra.TryGetValue("mode", out saved) || !Guid.TryParse(saved, out mode)) return;
            // A processor setting may have moved this mode out of its way since. Its own undo must not bring the mode back now.
            if (mode != Native.OverlayBestPerformance)
                foreach (JournalEntry e in Journal.Load())
                {
                    string held;
                    if (!e.Extra.TryGetValue(PowerCfgTweak.ModeWas, out held) || held != Native.OverlayBestPerformance.ToString()) continue;
                    e.Extra.Remove(PowerCfgTweak.ModeWas);
                    Journal.Update(e);
                }
            PowerMode.PutBack(mode, null);
        }
        static void Set(Guid mode) { PowerMode.Set(mode, "Plug in the charger first. This setting is for plugged-in use."); }
    }

    class AnimationTweak : Tweak
    {
        public override bool IsOn() { return !Sys.WindowAnimation() && !Sys.ControlAnimation() && Sys.MenuDelay() <= 100; }
        public override void Snapshot(JournalEntry entry)
        {
            entry.Extra["window"] = Sys.WindowAnimation() ? "1" : "0";
            entry.Extra["control"] = Sys.ControlAnimation() ? "1" : "0";
            entry.Extra["menu"] = Sys.MenuDelay().ToString(CultureInfo.InvariantCulture);
        }
        public override void TurnOn() { Set(false, false, Math.Min(Sys.MenuDelay(), 100)); }
        public override void TurnOff() { Set(true, true, 400); }
        public override void Restore(JournalEntry entry)
        {
            string window, control, menu; int delay;
            if (!entry.Extra.TryGetValue("window", out window) || !entry.Extra.TryGetValue("control", out control) || !entry.Extra.TryGetValue("menu", out menu)) return;
            if (!int.TryParse(menu, NumberStyles.None, CultureInfo.InvariantCulture, out delay) || delay > 5000) delay = 400;
            Set(window == "1", control == "1", delay);
        }
        static void Set(bool window, bool control, int menu)
        {
            Sys.SetWindowAnimation(window);
            Sys.SetControlAnimation(control);
            Sys.SetMenuDelay(menu);
        }
    }

    class HibernationTweak : Tweak
    {
        public override bool IsOn() { return !Sys.Hibernation(); }
        public override void Snapshot(JournalEntry entry) { }
        public override void TurnOn() { Sys.SetHibernation(false); }
        public override void TurnOff() { Sys.SetHibernation(true); }
        public override void Restore(JournalEntry entry) { Sys.SetHibernation(!entry.WasOn); }
    }

    class PowerIndexSpec
    {
        public string Subgroup, Setting;
        public int On, Off;
    }

    /// <summary>Plugged-in (AC) hidden processor/PCIe/USB power index managed via powercfg /qh & /setacvalueindex.</summary>
    class PowerCfgTweak : Tweak
    {
        public List<PowerIndexSpec> Pairs = new List<PowerIndexSpec>();

        public PowerCfgTweak Add(string subgroup, string setting, int onValue, int offValue)
        {
            Pairs.Add(new PowerIndexSpec { Subgroup = subgroup, Setting = setting, On = onValue, Off = offValue });
            return this;
        }

        public override string Unavailable()
        {
            return Pairs.Any(p => Sys.ReadPowerAc(p.Subgroup, p.Setting) >= 0) ? null : "This PC doesn't expose this power setting";
        }

        /// <summary>In an undo entry: the power mode this setting moved out of its way.</summary>
        public const string ModeWas = "pwr:mode";

        /// <summary>True when the power mode has its own, different value for any part of this setting.</summary>
        public bool OverriddenBy(Guid mode)
        {
            return mode != Guid.Empty && Pairs.Any(p => { int v = Sys.ModeValueAc(mode, p.Subgroup, p.Setting); return v >= 0 && v != p.On; });
        }

        /// <summary>On means it works: the plan has the values and the power mode in force doesn't replace them.</summary>
        public override bool IsOn() { return OnInPlan() && !OverriddenBy(PowerMode.InForce()); }

        public override string HeldBack() { return OnInPlan() && OverriddenBy(PowerMode.InForce()) ? "Overridden by the power mode" : null; }

        public override string AlsoChanges()
        {
            Guid mode = PowerMode.InForce();
            if (!OverriddenBy(mode)) return null;
            return "Also switches the plugged-in power mode" + (mode == Native.OverlayBestPerformance ? " from Best performance" : "") + " to Balanced, because the current mode overrides this.";
        }

        public bool OnInPlan()
        {
            int exposed = 0, matching = 0;
            foreach (PowerIndexSpec p in Pairs)
            {
                int v = Sys.ReadPowerAc(p.Subgroup, p.Setting);
                if (v < 0) continue;
                exposed++;
                if (v == p.On) matching++;
            }
            return exposed > 0 && matching == exposed;
        }

        public override void Snapshot(JournalEntry entry)
        {
            foreach (PowerIndexSpec p in Pairs)
            {
                int v = Sys.ReadPowerAc(p.Subgroup, p.Setting);
                if (v >= 0) entry.Extra["pwr:" + p.Setting] = v.ToString(CultureInfo.InvariantCulture);
            }
            entry.Extra["pwr:plan"] = Sys.PowerPlan().ToString(); // the plan these values belong to
        }

        public override void TurnOn()
        {
            Guid mode = PowerMode.InForce();
            bool inTheWay = OverriddenBy(mode);
            const string plugIn = "Plug in the charger first. This also changes the plugged-in power mode.";
            if (inTheWay && Sys.OnBattery()) throw new TweakException(plugIn); // before anything changes

            foreach (PowerIndexSpec p in Pairs)
                if (Sys.ReadPowerAc(p.Subgroup, p.Setting) >= 0 && Sys.ReadPowerAc(p.Subgroup, p.Setting) != p.On)
                    Sys.WritePowerAc(p.Subgroup, p.Setting, p.On);

            if (!inTheWay) return;
            JournalEntry entry = Journal.Find(Id);
            if (entry != null && !entry.Extra.ContainsKey(ModeWas))
            {
                entry.Extra[ModeWas] = mode.ToString();
                Journal.Update(entry);
            }
            PowerMode.Set(Guid.Empty, plugIn);
        }

        public override void TurnOff()
        {
            foreach (PowerIndexSpec p in Pairs)
                if (Sys.ReadPowerAc(p.Subgroup, p.Setting) >= 0) Sys.WritePowerAc(p.Subgroup, p.Setting, p.Off);
        }

        public override void Restore(JournalEntry entry)
        {
            // The mode first: if Windows refuses that, nothing has changed yet and the undo can be tried again.
            string saved; Guid plan;
            Guid mode;
            if (entry.Extra.TryGetValue(ModeWas, out saved) && Guid.TryParse(saved, out mode) && Sys.PluggedInMode() == Guid.Empty) // still as RigTune left it
                PowerMode.PutBack(mode, Id);

            // If another power plan is active now, the old values go back into the plan they came from.
            bool elsewhere = entry.Extra.TryGetValue("pwr:plan", out saved) && Guid.TryParse(saved, out plan) && plan != Guid.Empty
                             && plan != Sys.PowerPlan() && Sys.PowerPlans().ContainsKey(plan);
            Guid.TryParse(saved ?? "", out plan);
            foreach (PowerIndexSpec p in Pairs)
            {
                string raw; int old;
                if (!entry.Extra.TryGetValue("pwr:" + p.Setting, out raw) || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out old) || old < 0) continue;
                if (elsewhere) Sys.WritePowerAcIn(plan, p.Subgroup, p.Setting, old);
                else Sys.WritePowerAc(p.Subgroup, p.Setting, old);
            }
        }
    }

    /// <summary>Stops and disables Windows services safely, saving each one's original Start value for undo.</summary>
    class ServiceTweak : Tweak
    {
        public string ServiceName;
        public int DefaultStart = 2;

        /// <summary>More services switched with the first, each with the start mode Windows gives it.</summary>
        public readonly List<KeyValuePair<string, int>> Others = new List<KeyValuePair<string, int>>();

        public ServiceTweak With(string name, int defaultStart) { Others.Add(new KeyValuePair<string, int>(name, defaultStart)); return this; }

        IEnumerable<KeyValuePair<string, int>> Every()
        {
            if (ServiceName != null) yield return new KeyValuePair<string, int>(ServiceName, DefaultStart);
            foreach (KeyValuePair<string, int> o in Others) yield return o;
        }

        List<KeyValuePair<string, int>> Installed() { return Every().Where(s => Sys.ServiceStartMode(s.Key) >= 0).ToList(); }

        public override string Unavailable()
        {
            if (Installed().Count > 0) return null;
            return Every().Count() == 1 ? "Service isn't installed on this PC" : "These services aren't installed on this PC";
        }

        public override bool IsOn()
        {
            List<KeyValuePair<string, int>> installed = Installed();
            return installed.Count > 0 && installed.All(s => Sys.ServiceStartMode(s.Key) == 4);
        }

        public override void Snapshot(JournalEntry entry)
        {
            foreach (KeyValuePair<string, int> s in Every())
            {
                int cur = Sys.ServiceStartMode(s.Key);
                if (cur >= 0) entry.Extra["svc:" + s.Key] = cur.ToString(CultureInfo.InvariantCulture);
            }
        }

        public override void TurnOn() { foreach (KeyValuePair<string, int> s in Installed()) if (Sys.ServiceStartMode(s.Key) != 4) Sys.SetServiceStartMode(s.Key, 4, false); }
        public override void TurnOff() { foreach (KeyValuePair<string, int> s in Installed()) Sys.SetServiceStartMode(s.Key, s.Value, true); }

        public override void Restore(JournalEntry entry)
        {
            foreach (KeyValuePair<string, int> s in Every())
            {
                string raw; int old;
                if (entry.Extra.TryGetValue("svc:" + s.Key, out raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out old) && old >= 2 && old <= 4)
                    Sys.SetServiceStartMode(s.Key, old, old == 2);
            }
        }
    }

    /// <summary>Switches off scheduled tasks, saving whether each one was on.</summary>
    class TaskTweak : Tweak
    {
        public readonly List<string> Tasks = new List<string>();

        public TaskTweak Add(params string[] paths) { Tasks.AddRange(paths); return this; }

        List<string> Present() { return Tasks.Where(t => Sys.TaskState(t) >= 0).ToList(); }

        public override string Unavailable() { return Present().Count == 0 ? "These tasks aren't on this PC" : null; }

        public override bool IsOn()
        {
            List<string> present = Present();
            return present.Count > 0 && present.All(t => Sys.TaskState(t) == 0);
        }

        public override void Snapshot(JournalEntry entry)
        {
            foreach (string t in Tasks)
            {
                int state = Sys.TaskState(t);
                if (state >= 0) entry.Extra["task:" + t] = state.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Only writes a real change: Windows protects some tasks, and an undo must not fail on one that never changed.</summary>
        static void Switch(string task, bool on)
        {
            int state = Sys.TaskState(task);
            if (state >= 0 && state != (on ? 1 : 0)) Sys.SetTaskEnabled(task, on);
        }

        public override void TurnOn() { foreach (string t in Present()) Switch(t, false); }
        public override void TurnOff() { foreach (string t in Present()) Switch(t, true); }

        public override void Restore(JournalEntry entry)
        {
            foreach (string t in Tasks)
            {
                string raw;
                if (entry.Extra.TryGetValue("task:" + t, out raw)) Switch(t, raw == "1");
            }
        }
    }

    /// <summary>
    /// Windows' hidden Ultimate Performance plan. RigTune makes its copy under its own ID, so undo can switch back to
    /// the plan that was active and remove the copy again.
    /// </summary>
    class PowerPlanTweak : Tweak
    {
        public static readonly Guid Ultimate = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61");
        public static readonly Guid Copy = new Guid("3ff9831b-6f80-4830-8178-736cd4229e7b");

        static bool IsUltimate(Guid plan, Dictionary<Guid, string> plans)
        {
            if (plan == Ultimate || plan == Copy) return true;
            string name;
            return plans.TryGetValue(plan, out name) && name.IndexOf("Ultimate", StringComparison.OrdinalIgnoreCase) >= 0; // another app's copy
        }

        public override bool IsOn() { return IsUltimate(Sys.PowerPlan(), Sys.PowerPlans()); }

        public override void Snapshot(JournalEntry entry)
        {
            entry.Extra["plan:was"] = Sys.PowerPlan().ToString();
            entry.Extra["plan:copy"] = Sys.PowerPlans().ContainsKey(Copy) ? "1" : "0";
        }

        public override void TurnOn()
        {
            Dictionary<Guid, string> plans = Sys.PowerPlans();
            Guid use = plans.Keys.FirstOrDefault(g => IsUltimate(g, plans));
            if (use == Guid.Empty)
            {
                Sys.DuplicatePowerPlan(Ultimate, Copy);
                use = Copy;
            }
            Sys.SetPowerPlan(use);
        }

        public override void TurnOff() { Sys.SetPowerPlan(Native.PlanBalanced); }

        public override void Restore(JournalEntry entry)
        {
            string raw; Guid was;
            bool known = entry.Extra.TryGetValue("plan:was", out raw) && Guid.TryParse(raw, out was) && Sys.PowerPlans().ContainsKey(was);
            Sys.SetPowerPlan(known ? new Guid(raw) : Native.PlanBalanced);
            if (entry.Extra.TryGetValue("plan:copy", out raw) && raw == "0" && Sys.PowerPlan() != Copy && Sys.PowerPlans().ContainsKey(Copy))
                Sys.DeletePowerPlan(Copy);
        }
    }

    /// <summary>Memory integrity (HVCI). Left alone when a policy or a lock decides it.</summary>
    class MemoryIntegrityTweak : RegTweak
    {
        public const string Key = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";

        public MemoryIntegrityTweak() { Add(Hive.Machine, Key, "Enabled", 0, 1); }

        public override string Unavailable()
        {
            if (Reg.Int(Hive.Machine, Key, "Locked") == 1) return "Memory integrity is locked on this PC";
            if (Reg.Get(Hive.Machine, @"SOFTWARE\Policies\Microsoft\Windows\DeviceGuard", "HypervisorEnforcedCodeIntegrity") != null) return "Memory integrity is set by your organisation";
            if (Reg.Int(Hive.Machine, Key, "Enabled") != 1) return Reg.Int(Hive.Machine, Key, "Enabled") == 0 ? null : "Memory integrity isn't on";
            return null;
        }
    }

    /// <summary>Toggles NTFS fsutil behavior keys (disablelastaccess, disable8dot3).</summary>
    class FsutilTweak : Tweak
    {
        public List<string> Keys = new List<string>();
        public int OnMode = 1, OffMode = 2;

        public FsutilTweak Add(params string[] keys) { Keys.AddRange(keys); return this; }
        public override string Unavailable() { return Keys.All(k => Sys.FsutilBehavior(k) < 0) ? "Not supported on this drive" : null; }
        public override bool IsOn() { return Keys.All(k => Sys.FsutilBehavior(k) == OnMode); }
        public override void Snapshot(JournalEntry entry)
        {
            foreach (string k in Keys)
            {
                int cur = Sys.FsutilBehavior(k);
                if (cur >= 0) entry.Extra["fs:" + k] = cur.ToString(CultureInfo.InvariantCulture);
            }
        }
        public override void TurnOn() { foreach (string k in Keys) if (Sys.FsutilBehavior(k) != OnMode) Sys.SetFsutilBehavior(k, OnMode); }
        public override void TurnOff() { foreach (string k in Keys) Sys.SetFsutilBehavior(k, OffMode); }
        public override void Restore(JournalEntry entry)
        {
            foreach (string k in Keys)
            {
                string raw; int old;
                if (entry.Extra.TryGetValue("fs:" + k, out raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out old) && old >= 0 && old <= 3)
                    Sys.SetFsutilBehavior(k, old);
            }
        }
    }

    /// <summary>Disables Nagle's algorithm (TcpAckFrequency=1, TCPNoDelay=1) on active physical network adapters.</summary>
    class NicTweak : Tweak
    {
        const string Ifaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";

        public override string Unavailable() { return Sys.ActiveNicGuids().Count == 0 ? "No active physical network adapter found" : null; }

        public override bool IsOn()
        {
            List<string> nics = Sys.ActiveNicGuids();
            if (nics.Count == 0) return false;
            return nics.All(id => Reg.Int(Hive.Machine, Ifaces + id, "TcpAckFrequency") == 1 && Reg.Int(Hive.Machine, Ifaces + id, "TCPNoDelay") == 1);
        }

        public override void Snapshot(JournalEntry entry)
        {
            foreach (string id in Sys.ActiveNicGuids())
            {
                entry.Values.Add(RegSnapshot.Take(Hive.Machine, Ifaces + id, "TcpAckFrequency"));
                entry.Values.Add(RegSnapshot.Take(Hive.Machine, Ifaces + id, "TCPNoDelay"));
            }
        }

        public override void TurnOn()
        {
            foreach (string id in Sys.ActiveNicGuids())
            {
                Reg.Set(Hive.Machine, Ifaces + id, "TcpAckFrequency", 1, RegistryValueKind.DWord);
                Reg.Set(Hive.Machine, Ifaces + id, "TCPNoDelay", 1, RegistryValueKind.DWord);
            }
        }

        public override void TurnOff()
        {
            foreach (string id in Sys.ActiveNicGuids())
            {
                Reg.Delete(Hive.Machine, Ifaces + id, "TcpAckFrequency");
                Reg.Delete(Hive.Machine, Ifaces + id, "TCPNoDelay");
            }
        }

        public override void Restore(JournalEntry entry)
        {
            foreach (RegSnapshot v in entry.Values)
                if (v.Hive == Hive.Machine && v.Path.StartsWith(Ifaces, StringComparison.OrdinalIgnoreCase) &&
                    (string.Equals(v.Name, "TcpAckFrequency", StringComparison.OrdinalIgnoreCase) || string.Equals(v.Name, "TCPNoDelay", StringComparison.OrdinalIgnoreCase)))
                    v.Restore();
        }
    }

    /// <summary>Windows Update blocked by leftover policies. A work PC may be managed on purpose, so leave those alone.</summary>
    class WindowsUpdateTweak : RegTweak
    {
        const string Policy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";

        public WindowsUpdateTweak()
        {
            foreach (string name in new[] { "DisableWindowsUpdateAccess", "DoNotConnectToWindowsUpdateInternetLocations", "DisableOSUpgrade", "SetDisableUXWUAccess" })
                Settings.Add(new RegSetting { Hive = Hive.Machine, Path = Policy, Name = name, Ok = v => v == null || Equals(v, 0) });
            foreach (string name in new[] { "WUServer", "WUStatusServer", "UpdateServiceUrlAlternate" })
                Settings.Add(new RegSetting { Hive = Hive.Machine, Path = Policy, Name = name, Kind = RegistryValueKind.String });
            foreach (string name in new[] { "NoAutoUpdate", "UseWUServer" })
                Settings.Add(new RegSetting { Hive = Hive.Machine, Path = Policy + @"\AU", Name = name, Ok = v => v == null || Equals(v, 0) });
            Settings.Add(new RegSetting
            {
                Hive = Hive.Machine, Path = @"SYSTEM\CurrentControlSet\Services\wuauserv", Name = "Start",
                On = 3, Ok = v => v == null || !Equals(v, 4)
            });
        }

        public override string Unavailable() { return Machine.IsManaged() ? "Updates are managed by your work or school" : null; }
    }

    static class Catalog
    {
        const string Cv = @"Software\Microsoft\Windows\CurrentVersion\";
        const string Policies = @"SOFTWARE\Policies\Microsoft\";

        public const string Games = "Games", Speed = "Speed", Network = "Network and latency", Background = "Background activity", Storage = "Storage and privacy", Security = "Security";

        public static readonly List<Tweak> All = Build();

        public static Tweak Find(string id) { return All.FirstOrDefault(t => t.Id == id); }

        static List<Tweak> Build()
        {
            var list = new List<Tweak>();

            // ------------------------------------------------------------ games
            list.Add(new RegTweak
            {
                Id = "gamemode", Done = "Game Mode is on", Group = Games, Recommended = true, Title = "Game Mode",
                What = "Windows holds back updates and background work while you play."
            }.Add(new RegSetting { Hive = Hive.User, Path = @"Software\Microsoft\GameBar", Name = "AutoGameModeEnabled", On = 1, Off = 0, MissingIsOn = true }));

            list.Add(new RegTweak
            {
                Id = "gamedvr", Done = "Background game recording is off", Group = Games, Recommended = true, Title = "Turn off background game recording",
                What = "Stops Xbox Game Bar recording gameplay in the background, which uses some GPU and disk time.",
                Cost = "Game Bar can't save the last few seconds of play. OBS and NVIDIA recording still work."
            }.Add(Hive.User, @"System\GameConfigStore", "GameDVR_Enabled", 0, 1)
             .Add(Hive.User, Cv + "GameDVR", "AppCaptureEnabled", 0, 1)
             .Add(new RegSetting { Hive = Hive.User, Path = Cv + "GameDVR", Name = "HistoricalCaptureEnabled", On = 0, Off = 0, MissingIsOn = true }));

            list.Add(new GpuSchedulingTweak
            {
                Id = "hags", Done = "Hardware GPU scheduling is on", Group = Games, Recommended = true, NeedsAdmin = true, UserScope = false, After = "restart",
                Title = "Hardware GPU scheduling",
                What = "Lets the graphics card manage its own work queue. DLSS Frame Generation needs it.",
                Cost = "A few games run better with it off."
            });

            list.Add(new WindowedGamesTweak
            {
                Id = "windowed", Done = "Windowed games get the faster display path", Group = Games, Recommended = true, Title = "Faster windowed games",
                What = "Cuts input delay for DirectX 10 and 11 games in windowed or borderless mode."
            });

            list.Add(new DxSwitchTweak("VRROptimizeEnable")
            {
                Id = "vrr", Done = "Variable refresh rate optimization is on", Group = Games, Recommended = true, Title = "Variable refresh rate optimization",
                What = "Reduces frame pacing jitter on variable refresh rate and high-Hz displays."
            });

            list.Add(new RegTweak
            {
                Id = "mmcss", Done = "Game scheduling priority is raised", Group = Games, Recommended = true, NeedsAdmin = true, UserScope = false, After = "restart",
                Title = "High game scheduling priority (MMCSS)",
                What = "Gives active games higher CPU and GPU thread priority and halves reserved background CPU time."
            }.Add(Hive.Machine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 10, 20)
             .Add(Hive.Machine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority", 8, 2)
             .Add(Hive.Machine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "Priority", 6, 2)
             .Add(new RegSetting { Hive = Hive.Machine, Path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", Name = "Scheduling Category", Kind = RegistryValueKind.String, On = "High", Off = "Medium" })
             .Add(new RegSetting { Hive = Hive.Machine, Path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", Name = "SFIO Priority", Kind = RegistryValueKind.String, On = "High", Off = "Normal" }));

            if (Machine.IsWindows11)
                list.Add(new RegTweak
                {
                    Id = "globaltimer", Done = "Global high-precision timer requests are on", Group = Games, Recommended = true, NeedsAdmin = true, UserScope = false, After = "restart",
                    Title = "Global timer resolution requests",
                    What = "Lets games and frame limiters keep high-precision sleep timing across Windows 11."
                }.Add(Hive.Machine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", 1, null));

            list.Add(new PowerCfgTweak
            {
                Id = "pcieaspm", Done = "PCIe link power saving is off when plugged in", Group = Games, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Full PCIe speed when plugged in",
                What = "Stops Windows putting graphics card and NVMe PCIe lanes to sleep on AC power."
            }.Add("501a4d13-42af-4429-9fd1-a8218c268e20", "ee12f906-d277-404b-b6da-e5fa1a576df5", 0, 2));

            list.Add(new PowerCfgTweak
            {
                Id = "usbsuspend", Done = "USB selective suspend is off when plugged in", Group = Games, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Keep USB controllers awake when plugged in",
                What = "Prevents controllers, mice and audio interfaces pausing on AC power."
            }.Add("2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", 0, 1));

            list.Add(new RegTweak
            {
                Id = "rawmouse", Done = "Mouse acceleration is off", Group = Games, After = "sign out",
                Title = "1:1 raw mouse input (disable acceleration)",
                What = "Turns off Enhance Pointer Precision so cursor movement maps 1:1 to physical distance.",
                Cost = "Slow pointer moves on a trackpad will feel shorter."
            }.Add(new RegSetting { Hive = Hive.User, Path = @"Control Panel\Mouse", Name = "MouseSpeed", Kind = RegistryValueKind.String, On = "0", Off = "1" })
             .Add(new RegSetting { Hive = Hive.User, Path = @"Control Panel\Mouse", Name = "MouseThreshold1", Kind = RegistryValueKind.String, On = "0", Off = "6" })
             .Add(new RegSetting { Hive = Hive.User, Path = @"Control Panel\Mouse", Name = "MouseThreshold2", Kind = RegistryValueKind.String, On = "0", Off = "10" }));

            list.Add(new RegTweak
            {
                Id = "mpo", Done = "Multiplane overlay is off", Group = Games, NeedsAdmin = true, UserScope = false, After = "restart",
                Title = "Turn off multiplane overlay (MPO)",
                What = "Fixes flicker and stutter some NVIDIA and AMD cards show in borderless games and video.",
                Cost = "Only worth it if you see those problems. The desktop uses slightly more GPU power."
            }.Add(Hive.Machine, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", 5, null));

            list.Add(new ServiceTweak
            {
                Id = "xbox", Done = "Xbox services are off", Group = Games, NeedsAdmin = true, UserScope = false,
                ServiceName = "XblAuthManager", DefaultStart = 3,
                Title = "Turn off Xbox services",
                What = "Stops the Xbox sign-in, cloud save and accessory services from starting.",
                Cost = "Xbox app sign-in, Game Pass cloud saves and Xbox controller firmware updates stop working."
            }.With("XblGameSave", 3).With("XboxGipSvc", 3).With("XboxNetApiSvc", 3));

            list.Add(new MemoryIntegrityTweak
            {
                Id = "hvci", Done = "Memory integrity is off", Group = Games, NeedsAdmin = true, UserScope = false, After = "restart", Weakens = true,
                Title = "Turn off Memory integrity while gaming",
                What = "Microsoft suggests this to get more frame rate on gaming PCs: Windows stops checking drivers inside a virtual machine.",
                Cost = "Windows loses a protection that stops harmful drivers taking over. Turn it back on when you're done gaming."
            });

            // ------------------------------------------------------------ speed
            list.Add(new PowerModeTweak
            {
                Id = "powermode", Done = "Best performance mode when plugged in", Group = Speed, Recommended = true, Title = "Best performance when plugged in",
                What = "Lets the processor hold higher speeds while the charger is connected.",
                Cost = "More heat and fan noise."
            });

            list.Add(new AnimationTweak
            {
                Id = "animations", Done = "Window animations are off", Group = Speed, Title = "Snappier windows and menus",
                What = "Turns off window animations and shortens the menu delay.",
                Cost = "Windows open and close without motion."
            });

            list.Add(new RegTweak
            {
                Id = "transparency", Done = "Transparency is off", Group = Speed, Area = "ImmersiveColorSet", Title = "Turn off transparency",
                What = "Skips the blur behind the taskbar, Start and Settings. Helps most on integrated graphics.",
                Cost = "Those surfaces become a solid colour."
            }.Add(Hive.User, Cv + @"Themes\Personalize", "EnableTransparency", 0, 1));

            list.Add(new RegTweak
            {
                Id = "restartapps", Done = "Apps don't reopen after a restart", Group = Speed, Recommended = true, Title = "Don't reopen apps after a restart",
                What = "Stops Windows relaunching the apps you had open, so sign-in is quicker."
            }.Add(new RegSetting { Hive = Hive.User, Path = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon", Name = "RestartApps", On = 0, Off = 1, MissingIsOn = true }));

            const string CpuSub = "54533251-82be-4824-96c1-47b60b740d00";
            list.Add(new PowerCfgTweak
            {
                Id = "unpark", Done = "All CPU cores stay unparked when plugged in", Group = Speed, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Unpark all CPU cores when plugged in",
                What = "Keeps all P-cores and E-cores ready on AC power instead of waking them mid-frame.",
                Cost = "Slightly higher idle power draw while plugged in."
            }.Add(CpuSub, "0cc5b647-c1df-4637-891a-dec35c318583", 100, 4)
             .Add(CpuSub, "0cc5b647-c1df-4637-891a-dec35c318584", 100, 0));

            list.Add(new PowerCfgTweak
            {
                Id = "epp", Done = "CPU speed ramps instantly when plugged in", Group = Speed, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Instant CPU clock boost when plugged in (EPP 0%)",
                What = "Sets Energy Performance Preference to 0% on AC so clock speeds jump immediately under load. Battery settings stay untouched.",
                Cost = "More fan activity while plugged in."
            }.Add(CpuSub, "36687f9e-e3a5-4dbf-b1dc-15eb381c6863", 0, 45)
             .Add(CpuSub, "36687f9e-e3a5-4dbf-b1dc-15eb381c6864", 0, 45)
             .Add(CpuSub, "36687f9e-e3a5-4dbf-b1dc-15eb381c6865", 0, 33));

            list.Add(new PowerCfgTweak
            {
                Id = "boostpolicy", Done = "CPU Turbo Boost headroom is 100% on AC", Group = Speed, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Full processor Turbo Boost policy on AC",
                What = "Raises the AC boost policy cap from 60% to 100% for bursty workloads and games."
            }.Add(CpuSub, "45bcc044-d885-43e2-8605-ee0ec6e96b59", 100, 60));

            list.Add(new RegTweak
            {
                Id = "foreground", Done = "Foreground apps get priority CPU slices", Group = Speed, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Boost foreground app responsiveness",
                What = "Tunes Win32PrioritySeparation (38) so the active window and game respond faster under background load."
            }.Add(Hive.Machine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 38, 2));

            list.Add(new PowerCfgTweak
            {
                Id = "cpumin", Done = "The processor never slows down when plugged in", Group = Speed, NeedsAdmin = true, UserScope = false,
                Title = "Keep the processor at full speed when plugged in",
                What = "Sets the minimum processor state to 100% on AC, so there's no ramp-up delay at all.",
                Cost = "More heat, fan noise and power draw even when idle."
            }.Add(CpuSub, "893dee8e-2bef-41e0-89c6-b55d0929964c", 100, 5)
             .Add(CpuSub, "893dee8e-2bef-41e0-89c6-b55d0929964d", 100, 5));

            list.Add(new PowerCfgTweak
            {
                Id = "pcores", Done = "Apps prefer the fast cores when plugged in", Group = Speed, NeedsAdmin = true, UserScope = false,
                Title = "Prefer performance cores when plugged in",
                What = "On Intel hybrid processors, Windows puts busy and short work on P-cores first instead of E-cores.",
                Cost = "More power draw. Does nothing on processors with one kind of core."
            }.Add(CpuSub, "93b8b6dc-0698-4d1c-9ee4-0644e900c85d", 2, 5)
             .Add(CpuSub, "bae08b81-2d5e-4688-ad6a-13243356654b", 2, 5));

            list.Add(new RegTweak
            {
                Id = "throttling", Done = "Power throttling is off", Group = Speed, NeedsAdmin = true, UserScope = false, After = "restart",
                Title = "Turn off power throttling",
                What = "Stops Windows slowing down background apps to save power, so tools running behind a game keep their speed.",
                Cost = "Shorter battery life."
            }.Add(Hive.Machine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1, null));

            list.Add(new PowerPlanTweak
            {
                Id = "ultimate", Done = "The Ultimate Performance power plan is active", Group = Speed, NeedsAdmin = true, UserScope = false,
                Title = "Ultimate Performance power plan",
                What = "Windows' hidden plan for workstations: no power-saving delays anywhere. Undo switches back to your old plan and removes the copy.",
                Cost = "Much more power draw. Windows' power mode slider stops working while it's active."
            });

            list.Add(new ServiceTweak
            {
                Id = "sysmain", Done = "SysMain background preloading is off", Group = Speed, Recommended = true, NeedsAdmin = true, UserScope = false,
                ServiceName = "SysMain", DefaultStart = 2,
                Title = "Turn off SysMain (Superfetch) preloading",
                What = "Stops Windows preloading apps into RAM. Fast NVMe SSDs don't need it, freeing memory."
            });

            // ------------------------------------------------------------ network and latency
            list.Add(new RegTweak
            {
                Id = "qos", Done = "20% QoS bandwidth reserve is removed", Group = Network, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Remove 20% Windows bandwidth reserve",
                What = "Sets Psched NonBestEffortLimit to 0 so downloads and games can use the full connection."
            }.Add(Hive.Machine, Policies + @"Windows\Psched", "NonBestEffortLimit", 0, null));

            list.Add(new NicTweak
            {
                Id = "tcpnodelay", Done = "TCPNoDelay is enabled on active adapters", Group = Network, NeedsAdmin = true, UserScope = false, After = "restart",
                Title = "Lower online game ping jitter (TCPNoDelay)",
                What = "Sends small network packets immediately without batching (sets TcpAckFrequency and TCPNoDelay on active physical adapters).",
                Cost = "Slightly smaller packet batching during bulk transfers."
            });

            list.Add(new ServiceTweak
            {
                Id = "ndu", Done = "The network data usage monitor is off", Group = Network, NeedsAdmin = true, UserScope = false, After = "restart",
                ServiceName = "Ndu", DefaultStart = 2,
                Title = "Turn off the network data usage monitor",
                What = "Stops the Ndu driver counting every app's network traffic, which can slowly use up memory on some PCs.",
                Cost = "Settings no longer shows how much data each app has used."
            });

            // ------------------------------------------------------------ background
            list.Add(new RegTweak
            {
                Id = "edge", Done = "Edge doesn't run in the background", Group = Background, Recommended = true, NeedsAdmin = true, UserScope = false, Area = "Policy",
                Title = "Keep Edge from running in the background",
                What = "Stops Microsoft Edge preloading at sign-in and staying open after you close it.",
                Cost = "Edge opens slightly slower and says it's managed by your organization."
            }.Add(Hive.Machine, Policies + "Edge", "StartupBoostEnabled", 0, null)
             .Add(Hive.Machine, Policies + "Edge", "BackgroundModeEnabled", 0, null));

            list.Add(new RegTweak
            {
                Id = "ads", Done = "Windows ads and app suggestions are off", Group = Background, Recommended = true, Title = "Turn off ads and app suggestions",
                What = "Stops Windows installing promoted apps and showing offers in Start, Settings and File Explorer."
            }.Add(Hive.User, Cv + "ContentDeliveryManager", "SilentInstalledAppsEnabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SystemPaneSuggestionsEnabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SoftLandingEnabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SubscribedContent-310093Enabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SubscribedContent-338388Enabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SubscribedContent-338389Enabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SubscribedContent-338393Enabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SubscribedContent-353694Enabled", 0, 1)
             .Add(Hive.User, Cv + "ContentDeliveryManager", "SubscribedContent-353696Enabled", 0, 1)
             .Add(Hive.User, Cv + @"Explorer\Advanced", "ShowSyncProviderNotifications", 0, 1)
             .Add(Hive.User, Cv + @"Explorer\Advanced", "Start_IrisRecommendations", 0, 1)
             .Add(Hive.User, Cv + "UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, 1));

            list.Add(new RegTweak
            {
                Id = "sharing", Done = "Updates aren't uploaded to other PCs", Group = Background, Recommended = true, NeedsAdmin = true, UserScope = false, Area = "Policy",
                Title = "Don't upload updates to other PCs",
                What = "Windows can send update files from your PC to others. This keeps your upload speed for you."
            }.Add(Hive.Machine, Policies + @"Windows\DeliveryOptimization", "DODownloadMode", 0, null));

            if (Machine.IsWindows11)
                list.Add(new RegTweak
                {
                    Id = "widgets", Done = "Widgets are off", Group = Background, NeedsAdmin = true, UserScope = false, Area = "Policy", After = "sign out",
                    Title = "Turn off Widgets",
                    What = "Stops the Widgets board and the processes it keeps in memory.",
                    Cost = "Removes the weather and news button from the taskbar."
                }.Add(Hive.Machine, Policies + "Dsh", "AllowNewsAndInterests", 0, null));

            list.Add(new RegTweak
            {
                Id = "websearch", Done = "Start searches this PC only", Group = Background, NeedsAdmin = true, Area = "Policy", After = "sign out",
                Title = "Keep Start search on this PC",
                What = "Start looks through your apps, files and settings only, without waiting for web results.",
                Cost = "No web results in Start."
            }.Add(Hive.User, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null)
             .Add(Hive.User, Cv + "Search", "BingSearchEnabled", 0, null));

            list.Add(new RegTweak
            {
                Id = "bgapps", Done = "Store apps don't run in the background", Group = Background, Title = "Stop Store apps running in the background",
                What = "Apps from the Microsoft Store can't keep working once you close them.",
                Cost = "Mail, Calendar, Teams and other Store apps may miss notifications while closed."
            }.Add(Hive.User, Cv + "BackgroundAccessApplications", "GlobalUserDisabled", 1, 0));

            list.Add(new ServiceTweak
            {
                Id = "wsearch", Done = "Windows Search indexing is off", Group = Background, NeedsAdmin = true, UserScope = false,
                ServiceName = "WSearch", DefaultStart = 2,
                Title = "Turn off Windows Search indexing",
                What = "Stops Windows reading your files in the background to build its search index.",
                Cost = "Searching files in Start, File Explorer and Outlook becomes slow."
            });

            list.Add(new ServiceTweak
            {
                Id = "mapswer", Done = "Maps and error reporting services are off", Group = Background, NeedsAdmin = true, UserScope = false,
                ServiceName = "MapsBroker", DefaultStart = 2,
                Title = "Turn off Maps and error reporting services",
                What = "Stops offline map downloads and the service that sends crash reports to Microsoft.",
                Cost = "Offline maps don't update and crashes aren't reported, so fixes for them may come later."
            }.With("WerSvc", 3));

            if (Machine.IsWindows11)
                list.Add(new RegTweak
                {
                    Id = "copilot", Done = "Copilot button and service policy are off", Group = Background, NeedsAdmin = true, Area = "Policy", After = "sign out",
                    Title = "Turn off Windows Copilot",
                    What = "Hides the Copilot taskbar button and disables the Copilot policy.",
                    Cost = "Removes the built-in Copilot sidebar."
                }.Add(Hive.Machine, Policies + @"Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, null)
                 .Add(Hive.User, Cv + @"Explorer\Advanced", "ShowCopilotButton", 0, 1));

            // ------------------------------------------------------------ storage and privacy
            list.Add(new FsutilTweak
            {
                Id = "ntfsio", Done = "Extra NTFS timestamp and short-name writes are off", Group = Storage, Recommended = true, NeedsAdmin = true, UserScope = false, After = "restart",
                Title = "Skip extra SSD filename & timestamp writes",
                What = "Disables NTFS last-access stamp updates and 8.3 legacy short names to cut background NVMe metadata writes."
            }.Add("disablelastaccess", "disable8dot3"));

            list.Add(new RegTweak
            {
                Id = "recall", Done = "Windows Recall AI snapshots are disabled", Group = Storage, Recommended = true, NeedsAdmin = true, UserScope = false,
                Title = "Turn off Windows Recall / AI screen analysis",
                What = "Stops Windows AI data analysis and screenshot indexing overhead."
            }.Add(Hive.Machine, Policies + @"Windows\WindowsAI", "DisableAIDataAnalysis", 1, null));

            list.Add(new ServiceTweak
            {
                Id = "telemetry", Done = "Diagnostic telemetry service is off", Group = Storage, Recommended = true, NeedsAdmin = true, UserScope = false,
                ServiceName = "DiagTrack", DefaultStart = 2,
                Title = "Stop diagnostic telemetry service (DiagTrack)",
                What = "Stops Connected User Experiences and Telemetry background service uploads."
            });
            const string Experience = @"\Microsoft\Windows\Application Experience\"; // not SdbinstMergeDbTask: Windows protects it, and it sends nothing
            list.Add(new TaskTweak
            {
                Id = "teltasks", Done = "Telemetry tasks are off", Group = Storage, NeedsAdmin = true, UserScope = false,
                Title = "Turn off telemetry scheduled tasks",
                What = "Stops the compatibility and customer experience tasks that scan your apps and send the results to Microsoft.",
                Cost = "Windows may warn later about an app that doesn't work with a new version."
            }.Add(Experience + "Microsoft Compatibility Appraiser", Experience + "Microsoft Compatibility Appraiser Exp", Experience + "MareBackup",
                  Experience + "PcaPatchDbTask", @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator", @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip"));

            list.Add(new RegTweak
            {
                Id = "longpaths", Done = "Long file paths are allowed", Group = Storage, NeedsAdmin = true, UserScope = false,
                Title = "Allow long file paths",
                What = "Lets apps use paths longer than 260 characters, which stops errors with deep game mods and developer tools."
            }.Add(Hive.Machine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 1, 0));

            const string sense = Cv + @"StorageSense\Parameters\StoragePolicy";
            list.Add(new RegTweak
            {
                Id = "storagesense", Done = "Temporary files are cleaned every month", Group = Storage, Recommended = true, Title = "Clean temporary files every month",
                What = "Turns on Storage Sense for unused temporary files. Downloads and the Recycle Bin are left alone."
            }.Add(new RegSetting { Hive = Hive.User, Path = sense, Name = "01", On = 1, Off = 0 })
             .Add(new RegSetting { Hive = Hive.User, Path = sense, Name = "04", On = 1, Off = 1 })
             .Add(new RegSetting { Hive = Hive.User, Path = sense, Name = "08", On = 0, Off = 0 })
             .Add(new RegSetting { Hive = Hive.User, Path = sense, Name = "32", On = 0, Off = 0 })
             .Add(new RegSetting { Hive = Hive.User, Path = sense, Name = "2048", On = 30, Off = 0 }));

            list.Add(new HibernationTweak
            {
                Id = "hibernate", Done = "Hibernation is off", Group = Storage, NeedsAdmin = true, UserScope = false, Title = "Turn off hibernation",
                What = "Deletes hiberfil.sys" + HibernationSize() + ".",
                Cost = "Hibernate and Fast Startup stop working. On a laptop, hibernation saves your open work if the battery runs out during sleep."
            });

            list.Add(new RegTweak
            {
                Id = "diagnostics", Done = "Only required diagnostic data is sent", Group = Storage, Recommended = true, NeedsAdmin = true, Title = "Send only required diagnostic data",
                What = "Stops optional usage data and the advertising ID apps use to personalise ads."
            }.Add(new RegSetting { Hive = Hive.Machine, Path = Policies + @"Windows\DataCollection", Name = "AllowTelemetry", On = 1, Ok = v => v is int && (int)v <= 1 })
             .Add(Hive.User, Cv + "AdvertisingInfo", "Enabled", 0, 1)
             .Add(Hive.User, Cv + "Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1));

            // ------------------------------------------------------------ security (shown on the Security page)
            list.Add(new RegTweak
            {
                Id = "fileext", Done = "File extensions are shown", Group = Security, SecurityFix = true, FixLabel = "Show extensions", Title = "Show file extensions",
                What = "Makes a fake such as invoice.pdf.exe easy to spot."
            }.Add(Hive.User, Cv + @"Explorer\Advanced", "HideFileExt", 0, 1));

            list.Add(new RegTweak
            {
                Id = "autoplay", Done = "AutoPlay is off", Group = Security, SecurityFix = true, FixLabel = "Turn off AutoPlay", Title = "Turn off AutoPlay",
                What = "Nothing opens by itself when you plug in a USB drive."
            }.Add(Hive.User, Cv + @"Explorer\AutoplayHandlers", "DisableAutoplay", 1, 0));

            list.Add(new RegTweak
            {
                Id = "smartscreen", Done = "SmartScreen is on", Group = Security, SecurityFix = true, NeedsAdmin = true, UserScope = false, FixLabel = "Turn on SmartScreen", Title = "SmartScreen for downloaded apps",
                What = "Warns you before an unknown or known-bad download runs."
            }.Add(new RegSetting
            {
                Hive = Hive.Machine, Path = Cv + "Explorer", Name = "SmartScreenEnabled", Kind = RegistryValueKind.String, On = "Warn", Off = "Off",
                Ok = v => v == null || !string.Equals(v as string, "Off", StringComparison.OrdinalIgnoreCase)
            }).Add(new RegSetting { Hive = Hive.Machine, Path = Policies + @"Windows\System", Name = "EnableSmartScreen", Ok = v => v == null || !Equals(v, 0) }));

            list.Add(new WindowsUpdateTweak
            {
                Id = "winupdate", Done = "Windows Update is allowed", Group = Security, SecurityFix = true, NeedsAdmin = true, UserScope = false, Area = "Policy", After = "restart", FixLabel = "Allow updates", Title = "Allow Windows Update",
                What = "Removes the policies that stop this PC getting security updates."
            });

            return list;
        }

        static string HibernationSize()
        {
            try
            {
                var f = new FileInfo(Path.Combine(Env.SystemDrive, "hiberfil.sys"));
                return f.Exists && f.Length > 0 ? ", which takes up " + Fmt.Bytes(f.Length) : "";
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }
    }

    static class TweakEngine
    {
        static readonly object Gate = new object();

        /// <summary>Why this setting can't be switched right now, or null when it can.</summary>
        public static string WhyNot(Tweak t)
        {
            return t.Unavailable() ?? Env.Blocked(t.NeedsAdmin, t.UserScope);
        }

        public static void Set(Tweak t, bool on)
        {
            try { SetNow(t, on); }
            finally { Reread(t); }
        }

        /// <summary>The power plan, the power mode and the plan's values decide each other's state, so one change can flip several.</summary>
        public static List<Tweak> Linked(Tweak t)
        {
            return IsPower(t) ? Catalog.All.Where(IsPower).ToList() : new List<Tweak> { t };
        }

        static bool IsPower(Tweak t) { return t is PowerCfgTweak || t is PowerModeTweak || t is PowerPlanTweak; }

        static void Reread(Tweak changed)
        {
            foreach (Tweak t in Linked(changed))
            {
                try { Known.Read(t); }
                catch (Exception ex) { Log.Write("Couldn't read " + t.Id + " again: " + ex.Message); }
            }
        }

        static void SetNow(Tweak t, bool on)
        {
            lock (Gate)
            {
                string why = WhyNot(t);
                if (why != null) throw new TweakException(t.Title + ": " + why + ".");
                if (t.IsOn() == on) return;

                JournalEntry entry = Journal.Find(t.Id);
                if (!on && t.SecurityFix && entry == null)
                    throw new TweakException("RigTune doesn't turn off security settings it didn't change.");

                bool first = entry == null;
                if (first)
                {
                    entry = new JournalEntry { Id = t.Id, Title = t.Title, WasOn = !on, NeedsAdmin = t.NeedsAdmin };
                    t.Snapshot(entry);
                    Journal.Put(entry); // saved before anything changes
                }

                try
                {
                    bool backToStart = !first && entry.WasOn == on;
                    if (backToStart)
                    {
                        t.Restore(entry);
                        backToStart = t.IsOn() == on; // the old values may no longer be enough: a linked setting can have changed since
                    }
                    if (!backToStart)
                    {
                        if (on) t.TurnOn();
                        else t.TurnOff();
                    }
                    if (t.IsOn() != on) throw new TweakException("Windows didn't keep the change to “" + t.Title + "”.");
                    if (backToStart) Journal.Remove(t.Id);
                }
                catch (Exception ex)
                {
                    if (first) { try { t.Restore(Journal.Find(t.Id) ?? entry); Journal.Remove(t.Id); } catch (Exception undo) { Log.Write("Could not roll back " + t.Id + ": " + undo.Message); } }
                    Log.Write("Failed: " + t.Title + " -> " + (on ? "on" : "off") + ": " + ex.Message);
                    if (ex is UnauthorizedAccessException || ex is SecurityException)
                        throw new TweakException("Windows blocked the change to “" + t.Title + "”. Nothing was changed.");
                    throw;
                }
                Tell(t);
                Log.Write("Turned " + (on ? "on" : "off") + ": " + t.Title);
            }
        }

        public static void Undo(JournalEntry entry)
        {
            lock (Gate)
            {
                entry = Journal.Find(entry.Id) ?? entry; // undoing another setting may have added to it
                Tweak t = Catalog.Find(entry.Id);
                if (t != null)
                {
                    string why = Env.Blocked(t.NeedsAdmin, t.UserScope);
                    if (why != null) throw new TweakException(t.Title + ": " + why + ".");
                    try { t.Restore(entry); }
                    finally { Reread(t); }
                    Tell(t);
                }
                else if (entry.Id.StartsWith("startup:", StringComparison.Ordinal)) StartupList.Undo(entry);
                else Log.Write("Ignored an unknown undo entry: " + entry.Id);
                Journal.Remove(entry.Id);
                Log.Write("Undid: " + entry.Title);
            }
        }

        static void Tell(Tweak t)
        {
            if (t is RegTweak) Sys.Broadcast(t.Area);
        }
    }
}
