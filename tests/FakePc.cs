using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace RigTune.Tests
{
    class Failure : Exception { public Failure(string text) : base(text) { } }

    static class Check
    {
        public static void That(bool ok, string what) { if (!ok) throw new Failure(what); }

        public static void Same(object expected, object actual, string what)
        {
            if (!Equals(expected, actual)) throw new Failure(what + "\n      expected: " + expected + "\n      actual:   " + actual);
        }

        public static string Throws(Action work, string what)
        {
            try { work(); }
            catch (TweakException ex) { return ex.Message; }
            throw new Failure(what + " (nothing was refused)");
        }
    }

    /// <summary>
    /// A pretend PC: scratch folders, a scratch registry key and recorded system calls. The real code runs
    /// against it unchanged.
    /// </summary>
    static class FakePc
    {
        public static string Root;
        static string key;
        static readonly Dictionary<string, Delegate> Real = new Dictionary<string, Delegate>();

        public static readonly HashSet<string> ProtectedTasks = new HashSet<string>(); // not even an administrator can change these
        public static Guid Plan, Mode;
        public static Dictionary<string, int> ModeValues = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // "mode|setting"
        public static bool PrivateCopy, SayNoToElevation, Battery, WindowAnimation, ControlAnimation, Hibernation, HibernationIsStuck;
        public static int MenuDelay, Gpu, Broadcasts;
        public static long RecycleBin, StandbyBytes;
        public static double TimerMs;
        public static List<string> Opened = new List<string>();
        public static Dictionary<string, string> StoreApps;
        public static Dictionary<string, int> PowerAc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static Dictionary<string, int> Services = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static Dictionary<string, int> Fsutil = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static List<string> NicGuids = new List<string>();
        public static List<ProcessGroup> Processes = new List<ProcessGroup>();
        public static HashSet<int> FrozenPids = new HashSet<int>();
        public static List<int> Trimmed = new List<int>();
        public static Dictionary<Guid, string> Plans = new Dictionary<Guid, string>();
        public static Dictionary<string, int> OtherPlanPowerAc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static Dictionary<string, int> Tasks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static List<string> RestorePoints = new List<string>();
        public static string RestorePointRefusal;
        public static int ExplorerRestarts;
        public static string PickedFile; // what the person picks in a save or open prompt; null: they cancel

        public static void Create(string folder)
        {
            Root = Path.Combine(Path.GetFullPath(folder), "pc-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            key = @"Software\RigTuneTests-" + Guid.NewGuid().ToString("N");
            foreach (FieldInfo f in Seams()) Real[f.DeclaringType.Name + "." + f.Name] = (Delegate)f.GetValue(null);

            Sys.PowerPlan = () => Plan;
            Sys.PluggedInMode = () => Mode;
            Sys.ModeValueAc = (mode, sub, set) => { int v; return ModeValues.TryGetValue(mode + "|" + set, out v) ? v : -1; };
            Sys.SetPowerMode = m => Mode = m;
            Sys.OnBattery = () => Battery;
            Sys.WindowAnimation = () => WindowAnimation;
            Sys.SetWindowAnimation = v => WindowAnimation = v;
            Sys.ControlAnimation = () => ControlAnimation;
            Sys.SetControlAnimation = v => ControlAnimation = v;
            Sys.MenuDelay = () => MenuDelay;
            Sys.SetMenuDelay = v => MenuDelay = v;
            Sys.Hibernation = () => Hibernation;
            Sys.SetHibernation = v => { if (!HibernationIsStuck) Hibernation = v; };
            Sys.Broadcast = a => Broadcasts++;
            Sys.GpuScheduling = () => Gpu;
            Sys.RecycleBinBytes = () => RecycleBin;
            Sys.EmptyRecycleBin = () => { RecycleBin = 0; return true; };
            Sys.DownloadsFolder = () => Env.UserProfile + @"\Downloads";
            Sys.RunsInPrivateCopy = () => PrivateCopy;
            Sys.OpenFromDesktop = (file, args) => { Opened.Add("desktop|" + args); return true; };
            Sys.ReadPowerAc = (sub, set) => { int v; return PowerAc.TryGetValue(sub + "|" + set, out v) ? v : -1; };
            Sys.WritePowerAc = (sub, set, v) => PowerAc[sub + "|" + set] = v;
            Sys.ServiceStartMode = name => { int v; return Services.TryGetValue(name, out v) ? v : -1; };
            Sys.SetServiceStartMode = (name, mode, run) => Services[name] = mode;
            Sys.FsutilBehavior = k => { int v; return Fsutil.TryGetValue(k, out v) ? v : -1; };
            Sys.SetFsutilBehavior = (k, v) => Fsutil[k] = v;
            Sys.ActiveNicGuids = () => new List<string>(NicGuids);
            Sys.TimerResolutionMs = () => TimerMs;
            Sys.SetTimerResolution = on => { TimerMs = on ? 0.5 : 15.625; return TimerMs; };
            Sys.StandbyBytes = () => StandbyBytes;
            Sys.PurgeStandby = () =>
            {
                if (!Env.IsAdmin) throw new TweakException("Administrator rights are needed to purge the standby memory cache.");
                long cleared = StandbyBytes; StandbyBytes = 64L << 20; return Math.Max(0, cleared - StandbyBytes);
            };
            Sys.FreezeProcess = (pid, freeze) => { if (freeze) FrozenPids.Add(pid); else FrozenPids.Remove(pid); return true; };
            Sys.MemoryStatus = () => new Native.MemoryStatus { Length = 64, Load = 52, TotalPhys = 16UL << 30, AvailPhys = 8UL << 30, TotalPage = 48UL << 30, AvailPage = 32UL << 30 };
            Sys.TopMemory = () => new List<MemoryUser> { new MemoryUser { Name = "brave", Bytes = 900L << 20 } };
            Sys.RunningProcesses = () => Processes.Select(p => new ProcessGroup { Name = p.Name, Pids = (int[])p.Pids.Clone(), Bytes = p.Bytes, Protected = p.Protected }).ToList();
            Sys.TrimProcess = pid => { Trimmed.Add(pid); return true; };
            Sys.PowerPlans = () => new Dictionary<Guid, string>(Plans);
            Sys.SetPowerPlan = g => { if (!Plans.ContainsKey(g)) throw new TweakException("no such plan"); Plan = g; };
            Sys.DuplicatePowerPlan = (from, to) => Plans[to] = "Ultimate Performance";
            Sys.DeletePowerPlan = g => { if (g != Plan) Plans.Remove(g); };
            Sys.WritePowerAcIn = (plan, sub, set, v) => OtherPlanPowerAc[plan + "|" + sub + "|" + set] = v;
            Sys.TaskState = t => { int v; return Tasks.TryGetValue(t, out v) ? v : -1; };
            Sys.SetTaskEnabled = (t, on) =>
            {
                if (ProtectedTasks.Contains(t)) throw new TweakException("Windows didn't allow RigTune to change the task " + t + ".");
                Tasks[t] = on ? 1 : 0;
            };
            Sys.CreateRestorePoint = d => { if (RestorePointRefusal != null) return RestorePointRefusal; RestorePoints.Add(d); return null; };
            Sys.RestartExplorer = () => ExplorerRestarts++;
            StartupList.StoreAppNames = () => StoreApps;
            Ui.Shell.Start = (file, args) => Opened.Add(file + "|" + args);
            Ui.Shell.StartElevated = (file, args) => { Opened.Add("admin|" + args); return !SayNoToElevation; };
            Ui.Shell.Failed = text => { };
            Ui.Shell.PickSave = (name, filter) => PickedFile;
            Ui.Shell.PickOpen = filter => PickedFile;
            Reset();
        }

        /// <summary>Every replaceable call that reaches outside RigTune.</summary>
        static IEnumerable<FieldInfo> Seams()
        {
            return new[] { typeof(Sys), typeof(StartupList), typeof(Ui.Shell) }.SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
                .Where(f => typeof(Delegate).IsAssignableFrom(f.FieldType));
        }

        /// <summary>A clean PC for the next test, plus a check that nothing points at the real one.</summary>
        public static void Reset()
        {
            Known.ForgetAll(); // answers about the last fake PC
            Registry.CurrentUser.DeleteSubKeyTree(key, false);
            Env.UserHivePrefix = key + @"\User";
            Env.MachineHivePrefix = key + @"\Machine";
            Registry.CurrentUser.CreateSubKey(Env.UserHivePrefix).Dispose(); // a real PC always has both
            Registry.CurrentUser.CreateSubKey(Env.MachineHivePrefix).Dispose();
            if (Directory.Exists(Root)) Wipe(Root);

            Env.UserProfile = Dir(@"C\Users\me");
            Env.LocalAppData = Dir(@"C\Users\me\AppData\Local");
            Env.RoamingAppData = Dir(@"C\Users\me\AppData\Roaming");
            Env.Temp = Dir(@"C\Users\me\AppData\Local\Temp");
            Env.ProgramData = Dir(@"C\ProgramData");
            Env.Windows = Dir(@"C\Windows");
            Env.SystemDrive = Dir("C") + "\\";
            Env.DataDir = Path.Combine(Env.LocalAppData, "RigTune");
            Env.IsAdmin = true;
            Env.OtherUser = false;
            Env.PrivateCopy = false;

            Plan = Native.PlanBalanced; Mode = Guid.Empty; ModeValues.Clear();
            PrivateCopy = false; SayNoToElevation = false; Battery = false; WindowAnimation = true; ControlAnimation = true; MenuDelay = 400;
            Hibernation = true; HibernationIsStuck = false; Gpu = 1; RecycleBin = 0; Broadcasts = 0;
            TimerMs = 15.625; StandbyBytes = 2400L << 20;
            Opened.Clear();
            StoreApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            PowerAc.Clear();
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|0cc5b647-c1df-4637-891a-dec35c318583"] = 4;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|0cc5b647-c1df-4637-891a-dec35c318584"] = 0;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|36687f9e-e3a5-4dbf-b1dc-15eb381c6863"] = 45;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|36687f9e-e3a5-4dbf-b1dc-15eb381c6864"] = 45;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|36687f9e-e3a5-4dbf-b1dc-15eb381c6865"] = 33;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|45bcc044-d885-43e2-8605-ee0ec6e96b59"] = 60;
            PowerAc["501a4d13-42af-4429-9fd1-a8218c268e20|ee12f906-d277-404b-b6da-e5fa1a576df5"] = 2;
            PowerAc["2a737441-1930-4402-8d77-b2bebba308a3|48e6b7a6-50f5-4782-a5d4-53bb8f07e226"] = 1;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|893dee8e-2bef-41e0-89c6-b55d0929964c"] = 5;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|93b8b6dc-0698-4d1c-9ee4-0644e900c85d"] = 5;
            PowerAc["54533251-82be-4824-96c1-47b60b740d00|bae08b81-2d5e-4688-ad6a-13243356654b"] = 5;

            Services.Clear();
            Services["SysMain"] = 2;
            Services["DiagTrack"] = 2;
            Services["XblAuthManager"] = 3;
            Services["XblGameSave"] = 3;
            Services["XboxNetApiSvc"] = 3; // XboxGipSvc isn't installed here
            Services["WSearch"] = 2;
            Services["MapsBroker"] = 2;
            Services["WerSvc"] = 3;

            Plans.Clear();
            Plans[Native.PlanBalanced] = "Balanced";
            Plans[Native.PlanHighPerformance] = "High performance";
            OtherPlanPowerAc.Clear();
            Tasks.Clear(); ProtectedTasks.Clear();
            Tasks[@"\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser"] = 1;
            Tasks[@"\Microsoft\Windows\Application Experience\PcaPatchDbTask"] = 1;
            Tasks[@"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator"] = 0;
            RestorePoints.Clear();
            RestorePointRefusal = null;
            ExplorerRestarts = 0;
            PickedFile = null;
            Trimmed.Clear();

            Fsutil.Clear();
            Fsutil["disablelastaccess"] = 2;
            Fsutil["disable8dot3"] = 2;

            NicGuids.Clear();
            NicGuids.Add("{11111111-2222-3333-4444-555555555555}");

            FrozenPids.Clear();
            Processes.Clear();
            Processes.Add(new ProcessGroup { Name = "brave", Pids = new[] { 9101, 9102 }, Bytes = 640L << 20 });
            Processes.Add(new ProcessGroup { Name = "Discord", Pids = new[] { 9201 }, Bytes = 280L << 20 });
            Processes.Add(new ProcessGroup { Name = "dwm", Pids = new[] { 500 }, Bytes = 180L << 20, Protected = true });

            foreach (string p in new[] { Env.UserProfile, Env.LocalAppData, Env.RoamingAppData, Env.Temp, Env.ProgramData, Env.Windows, Env.SystemDrive, Env.DataDir })
                if (!p.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) throw new Failure("SAFETY: a path points at the real PC: " + p);
            foreach (FieldInfo f in Seams())
                if (ReferenceEquals(Real[f.DeclaringType.Name + "." + f.Name], f.GetValue(null))) throw new Failure("SAFETY: " + f.DeclaringType.Name + "." + f.Name + " still reaches the real PC");
        }

        public static void Destroy()
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, false);
            if (Directory.Exists(Root)) Wipe(Root);
        }

        // ---------------------------------------------------------------- files

        public static string Dir(string relative)
        {
            string p = Path.Combine(Root, relative);
            Directory.CreateDirectory(p);
            return p;
        }

        public static string Put(string path, int size, int ageDays)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, new byte[size]);
            Age(path, ageDays);
            return path;
        }

        public static void Age(string path, int days)
        {
            DateTime when = DateTime.UtcNow.AddDays(-days).AddMinutes(-5);
            if (Directory.Exists(path)) { Directory.SetCreationTimeUtc(path, when); Directory.SetLastWriteTimeUtc(path, when); }
            else { File.SetCreationTimeUtc(path, when); File.SetLastWriteTimeUtc(path, when); }
        }

        public static void Junction(string link, string target)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c mklink /J \"" + link + "\" \"" + target + "\"");
            start.UseShellExecute = false; start.CreateNoWindow = true; start.RedirectStandardOutput = true;
            using (Process p = Process.Start(start)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(); }
            Check.That(Directory.Exists(link), "test setup: junction was not made");
        }

        /// <summary>Deletes the scratch tree without following links.</summary>
        static void Wipe(string dir)
        {
            foreach (string f in Directory.GetFiles(@"\\?\" + dir.Replace(@"\\?\", ""))) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
            foreach (string d in Directory.GetDirectories(@"\\?\" + dir.Replace(@"\\?\", "")))
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) Directory.Delete(d, false); else Wipe(d);
            File.SetAttributes(@"\\?\" + dir.Replace(@"\\?\", ""), FileAttributes.Directory);
            Directory.Delete(@"\\?\" + dir.Replace(@"\\?\", ""), false);
        }

        // ---------------------------------------------------------------- registry

        /// <summary>Every key and value in the scratch registry as text, to prove two states are identical.</summary>
        public static string Dump()
        {
            var sb = new StringBuilder();
            foreach (string hive in new[] { "User", "Machine" })
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key + "\\" + hive))
                    if (k != null) Dump(sb, k, hive);
            sb.Append("mode=" + Mode + " window=" + WindowAnimation + " control=" + ControlAnimation + " menu=" + MenuDelay + " hibernation=" + Hibernation);
            sb.Append(" power=" + string.Join(",", PowerAc.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));
            sb.Append(" svc=" + string.Join(",", Services.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));
            sb.Append(" fs=" + string.Join(",", Fsutil.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));
            sb.Append(" plan=" + Plan + " plans=" + string.Join(",", Plans.Keys.OrderBy(g => g.ToString(), StringComparer.Ordinal)));
            sb.Append(" otherplan=" + string.Join(",", OtherPlanPowerAc.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));
            sb.Append(" tasks=" + string.Join(",", Tasks.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));
            return sb.ToString();
        }

        static void Dump(StringBuilder sb, RegistryKey k, string path)
        {
            sb.AppendLine("[" + path + "]");
            foreach (string name in k.GetValueNames().OrderBy(n => n, StringComparer.Ordinal))
                sb.AppendLine("  " + name + " (" + k.GetValueKind(name) + ") = " + Show(k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)));
            foreach (string name in k.GetSubKeyNames().OrderBy(n => n, StringComparer.Ordinal))
                using (RegistryKey sub = k.OpenSubKey(name)) Dump(sb, sub, path + "\\" + name);
        }

        static string Show(object v)
        {
            if (v is byte[]) return BitConverter.ToString((byte[])v);
            if (v is string[]) return string.Join("|", (string[])v);
            return Convert.ToString(v);
        }
    }
}
