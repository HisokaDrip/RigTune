using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace RigTune
{
    /// <summary>
    /// Calls that change Windows outside the registry. Each one is a replaceable delegate so the tests
    /// can swap in a fake PC and never touch the real one.
    /// </summary>
    static class Sys
    {
        const string PowerSchemes = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";

        public static Func<Guid> PowerPlan = Native.ActivePlan;
        public static Func<Guid> PluggedInMode = delegate
        {
            Guid g;
            string saved = Reg.Text(Hive.Machine, PowerSchemes, "ActiveOverlayAcPowerScheme");
            if (saved != null && Guid.TryParse(saved, out g)) return g;
            return Native.PowerGetEffectiveOverlayScheme(out g) == 0 ? g : Guid.Empty;
        };
        public static Action<Guid> SetPowerMode = delegate(Guid mode)
        {
            uint error = Native.PowerSetActiveOverlayScheme(mode);
            if (error != 0) throw new TweakException("Windows refused the power mode change (error " + error + ").");
        };
        /// <summary>What a power mode itself sets for a plugged-in setting, or -1 when it leaves the setting to the plan.</summary>
        public static Func<Guid, string, string, int> ModeValueAc = delegate(Guid mode, string subgroup, string setting)
        {
            // Asked about a setting the mode doesn't define, Windows answers with a default. Only the registry tells them apart.
            string own = PowerSchemes + "\\" + mode + "\\" + subgroup + "\\" + setting;
            string shipped = @"SYSTEM\CurrentControlSet\Control\Power\PowerSettings\" + subgroup + "\\" + setting + @"\DefaultPowerSchemeValues\" + mode;
            int? defined = Reg.Int(Hive.Machine, own, "ACSettingIndex") ?? Reg.Int(Hive.Machine, shipped, "ProvAcSettingIndex") ?? Reg.Int(Hive.Machine, shipped, "AcSettingIndex");
            return defined.HasValue ? Native.PlanValueAc(mode, new Guid(subgroup), new Guid(setting)) ?? defined.Value : -1;
        };
        public static Func<bool> OnBattery = delegate
        {
            Native.PowerStatus s;
            return Native.GetSystemPowerStatus(out s) && s.AcLine == 0;
        };

        public static Func<bool> WindowAnimation = () => Native.WindowAnimation;
        public static Action<bool> SetWindowAnimation = v => Native.WindowAnimation = v;
        public static Func<bool> ControlAnimation = () => Native.ControlAnimation;
        public static Action<bool> SetControlAnimation = v => Native.ControlAnimation = v;
        public static Func<int> MenuDelay = () => Native.MenuDelay;
        public static Action<int> SetMenuDelay = v => Native.MenuDelay = v;

        public static Func<bool> Hibernation = Native.HibernationFilePresent;
        public static Action<bool> SetHibernation = delegate(bool on)
        {
            int code = Run(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), on ? "/hibernate on" : "/hibernate off", 30000);
            if (code != 0) throw new TweakException("powercfg could not change hibernation (code " + code + ").");
        };

        public static Action<string> Broadcast = Native.BroadcastSettings;

        /// <summary>1 = supported, 2 = running now.</summary>
        public static Func<int> GpuScheduling = delegate
        {
            bool supported, enabled;
            Native.GpuScheduling(out supported, out enabled);
            return (supported ? 1 : 0) | (enabled ? 2 : 0);
        };

        public static Func<long> RecycleBinBytes = delegate { long b, n; return Native.RecycleBin(out b, out n) ? b : 0; };
        public static Func<bool> EmptyRecycleBin = Native.EmptyRecycleBin;

        public static Func<string> DownloadsFolder = Native.DownloadsFolder;
        public static Func<bool> RunsInPrivateCopy = CheckPrivateCopy;

        /// <summary>Asks the desktop itself to open a program, which starts it outside the current app's private copy.</summary>
        public static Func<string, string, bool> OpenFromDesktop = OpenThroughDesktop;

        // ---------------------------------------------------------------- hardware, services and live boost seams

        public static Func<string, string, int> ReadPowerAc = QueryPowerAc;
        public static Action<string, string, int> WritePowerAc = ApplyPowerAc;
        public static Func<string, int> ServiceStartMode = ReadServiceStartMode;
        public static Action<string, int, bool> SetServiceStartMode = ApplyServiceStartMode;
        public static Func<string, int> FsutilBehavior = ReadFsutilMode;
        public static Action<string, int> SetFsutilBehavior = ApplyFsutilMode;
        public static Func<List<string>> ActiveNicGuids = FindActiveNicGuids;

        public static Func<double> TimerResolutionMs = Native.QueryTimerResolutionMs;
        public static Func<bool, double> SetTimerResolution = delegate(bool on)
        {
            double actual;
            return Native.SetTimerResolutionHalfMs(on, out actual) ? actual : TimerResolutionMs();
        };
        public static Func<long> StandbyBytes = Native.StandbyMemoryBytes;
        public static Func<long> PurgeStandby = delegate
        {
            long before, after; string error;
            if (!Native.PurgeStandbyList(out before, out after, out error)) throw new TweakException(error);
            return Math.Max(0, before - after);
        };
        public static Func<int, bool, bool> FreezeProcess = Native.FreezeProcess;
        public static Func<Native.MemoryStatus> MemoryStatus = Native.Memory;
        public static Func<List<MemoryUser>> TopMemory = () => Machine.TopMemory(6);
        public static Func<List<ProcessGroup>> RunningProcesses = ReadRunningProcesses;
        public static Func<int, bool> TrimProcess = Native.TrimProcess;

        // ---------------------------------------------------------------- power plans, scheduled tasks and tools

        /// <summary>Every power plan on the PC and its name.</summary>
        public static Func<Dictionary<Guid, string>> PowerPlans = ListPowerPlans;
        public static Action<Guid> SetPowerPlan = delegate(Guid plan)
        {
            if (Run(PowerCfg, "/setactive " + plan, 10000) != 0) throw new TweakException("Windows refused to switch power plan.");
            powerCache = null;
        };
        public static Action<Guid, Guid> DuplicatePowerPlan = delegate(Guid source, Guid copy)
        {
            if (Run(PowerCfg, "/duplicatescheme " + source + " " + copy, 10000) != 0)
                throw new TweakException("Windows doesn't offer that power plan on this PC. Laptops with Modern Standby only have Balanced.");
        };
        public static Action<Guid> DeletePowerPlan = delegate(Guid plan) { Run(PowerCfg, "/delete " + plan, 10000); };
        public static Action<Guid, string, string, int> WritePowerAcIn = delegate(Guid plan, string subgroup, string setting, int value)
        {
            if (Run(PowerCfg, string.Format(CultureInfo.InvariantCulture, "/setacvalueindex {0} {1} {2} {3}", plan, subgroup, setting, value), 10000) != 0)
                throw new TweakException("powercfg refused the power setting change.");
        };

        /// <summary>-1: no such task, 0: disabled, 1: enabled.</summary>
        public static Func<string, int> TaskState = ReadTaskState;
        public static Action<string, bool> SetTaskEnabled = ApplyTaskEnabled;

        /// <summary>Makes a System Restore point. Returns null when Windows made one, otherwise why not.</summary>
        public static Func<string, string> CreateRestorePoint = MakeRestorePoint;

        /// <summary>Closes File Explorer and starts it again, which applies taskbar and Explorer settings at once.</summary>
        public static Action RestartExplorer = RestartShell;

        /// <summary>Runs a Windows command-line tool hidden and captures stdout/stderr.</summary>
        public static string Capture(string exe, string arguments, int timeoutMs)
        {
            var start = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (Process p = Process.Start(start))
            {
                // Both pipes are read at once: a tool that fills one while RigTune waits on the other would hang.
                var stderr = new System.Text.StringBuilder();
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
                p.BeginErrorReadLine();
                string stdout = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) return "";
                p.WaitForExit(); // lets the error reader finish
                lock (stderr) return string.IsNullOrEmpty(stdout) ? stderr.ToString() : stdout;
            }
        }

        /// <summary>Runs a Windows command-line tool hidden and returns its exit code (-1 if it timed out).</summary>
        public static int Run(string exe, string arguments, int timeoutMs)
        {
            var start = new ProcessStartInfo(exe, arguments);
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            using (Process p = Process.Start(start))
                return p.WaitForExit(timeoutMs) ? p.ExitCode : -1;
        }

        static readonly object shellGate = new object();
        static BlockingCollection<Action> shellWork;
        public static int ShellTimeout = 15000; // the tests shorten it

        /// <summary>
        /// Shell objects only work on a single-threaded apartment. All lookups take turns on one that stays open:
        /// with a short-lived thread for each, the first to finish breaks objects the others are still using.
        /// </summary>
        public static T OnShellThread<T>(Func<T> work, T fallback)
        {
            BlockingCollection<Action> mine;
            lock (shellGate) mine = shellWork ?? (shellWork = StartShellThread());
            T result = fallback;
            var done = new ManualResetEvent(false);
            mine.Add(delegate
            {
                try { result = work(); }
                catch (Exception ex) { Log.Write("Shell query failed: " + ex.Message); }
                done.Set();
            });
            if (done.WaitOne(ShellTimeout)) return result;
            lock (shellGate) if (shellWork == mine) shellWork = null; // stuck, so the next lookup gets a new thread
            Log.Write("Shell query took too long.");
            return fallback;
        }

        static BlockingCollection<Action> StartShellThread()
        {
            var work = new BlockingCollection<Action>();
            var thread = new Thread(delegate() { foreach (Action next in work.GetConsumingEnumerable()) next(); });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            return work;
        }

        // ------------------------------------------------ started inside another app?

        /// <summary>
        /// Packaged apps give the programs they start a private copy of the user's registry. A change made
        /// there looks fine from the inside but never reaches Windows. Write a marker, then ask a Windows
        /// service whether it can see it.
        /// </summary>
        static bool CheckPrivateCopy()
        {
            const string path = @"Software\RigTune";
            string marker = Guid.NewGuid().ToString("N");
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(path)) k.SetValue("Marker", marker);
                string seen;
                bool answered = ReadThroughWindows(Env.Sid + "\\" + path, "Marker", out seen);
                return answered && seen != marker;
            }
            catch (Exception ex)
            {
                Log.Write("Could not check for a private registry copy: " + ex.Message);
                return false;
            }
            finally
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(path, true)) if (k != null) k.DeleteValue("Marker", false);
                    Registry.CurrentUser.DeleteSubKey(path, false);
                }
                catch (Exception) { }
            }
        }

        static bool ReadThroughWindows(string path, string name, out string value)
        {
            value = null;
            using (var registry = new ManagementClass(@"root\default:StdRegProv"))
            {
                // A control read first: if even this fails, the answer says nothing about the marker.
                if (Query(registry, Env.Sid + @"\Environment", "TEMP", out value) != 0) return false;
                Query(registry, path, name, out value);
                return true;
            }
        }

        static uint Query(ManagementClass registry, string path, string name, out string value)
        {
            using (ManagementBaseObject input = registry.GetMethodParameters("GetStringValue"))
            {
                input["hDefKey"] = 0x80000003u; // HKEY_USERS
                input["sSubKeyName"] = path;
                input["sValueName"] = name;
                using (ManagementBaseObject output = registry.InvokeMethod("GetStringValue", input, null))
                {
                    value = output["sValue"] as string;
                    return (uint)output["ReturnValue"];
                }
            }
        }

        static bool OpenThroughDesktop(string exe, string arguments)
        {
            return OnShellThread(delegate
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                int window;
                dynamic desktop = shell.Windows().FindWindowSW(0, 0, 8, out window, 1);
                desktop.Document.Application.ShellExecute(exe, arguments, Path.GetDirectoryName(exe), "open", 1);
                return true;
            }, false);
        }

        static string PowerCfg { get { return Path.Combine(Environment.SystemDirectory, "powercfg.exe"); } }

        static Dictionary<Guid, string> ListPowerPlans()
        {
            var plans = new Dictionary<Guid, string>();
            foreach (Match m in Regex.Matches(Capture(PowerCfg, "/list", 8000), @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\(([^)]*)\)"))
                plans[new Guid(m.Groups[1].Value)] = m.Groups[2].Value.Trim();
            return plans;
        }

        static void SplitTask(string path, out string folder, out string name)
        {
            int cut = path.LastIndexOf('\\');
            folder = cut <= 0 ? "\\" : path.Substring(0, cut);
            name = path.Substring(cut + 1);
        }

        static int ReadTaskState(string path)
        {
            string folder, name;
            SplitTask(path, out folder, out name);
            try
            {
                dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                service.Connect();
                dynamic task = service.GetFolder(folder).GetTask(name);
                return (bool)task.Enabled ? 1 : 0;
            }
            catch (FileNotFoundException) { return -1; }      // no such task
            catch (DirectoryNotFoundException) { return -1; } // no such folder
            catch (UnauthorizedAccessException) { return -1; }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                Log.Write("Couldn't read the task " + path + ": " + ex.Message.Trim());
                return -1;
            }
        }

        static void ApplyTaskEnabled(string path, bool enabled)
        {
            string folder, name;
            SplitTask(path, out folder, out name);
            try
            {
                dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
                service.Connect();
                dynamic task = service.GetFolder(folder).GetTask(name);
                task.Enabled = enabled;
            }
            catch (UnauthorizedAccessException) { throw new TweakException("Windows didn't allow RigTune to change the task " + name + "."); }
            catch (System.Runtime.InteropServices.COMException ex) { throw new TweakException("Windows refused the change to the task " + name + " (" + ex.Message.Trim() + ")."); }
        }

        static string MakeRestorePoint(string description)
        {
            try
            {
                using (var restore = new ManagementClass(@"\\.\root\default", "SystemRestore", null))
                using (ManagementBaseObject input = restore.GetMethodParameters("CreateRestorePoint"))
                {
                    input["Description"] = description;
                    input["RestorePointType"] = 12u; // MODIFY_SETTINGS
                    input["EventType"] = 100u;       // BEGIN_SYSTEM_CHANGE
                    using (ManagementBaseObject output = restore.InvokeMethod("CreateRestorePoint", input, null))
                    {
                        uint code = Convert.ToUInt32(output["ReturnValue"], CultureInfo.InvariantCulture);
                        if (code == 0) return null;
                        if (code == 1058) return "System Restore is turned off for this drive. Turn on System Protection in Windows first.";
                        return "Windows couldn't make a restore point (error " + code + ").";
                    }
                }
            }
            catch (ManagementException ex) { return "Windows couldn't make a restore point: " + ex.Message.Trim(); }
            catch (UnauthorizedAccessException) { return "Making a restore point needs administrator rights."; }
            catch (System.Runtime.InteropServices.COMException ex) { return "Windows couldn't make a restore point: " + ex.Message.Trim(); }
        }

        static void RestartShell()
        {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (Process p in Process.GetProcessesByName("explorer"))
                using (p)
                {
                    if (p.SessionId != session) continue;
                    try { p.Kill(); p.WaitForExit(5000); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            Thread.Sleep(1500); // Windows usually starts it again by itself
            bool running = Process.GetProcessesByName("explorer").Any(p => { using (p) return p.SessionId == session; });
            if (!running) Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")).Dispose();
        }

        static string powerCache;
        static DateTime powerCacheAt;

        static int QueryPowerAc(string subgroupGuid, string settingGuid)
        {
            if (powerCache == null || (DateTime.UtcNow - powerCacheAt).TotalSeconds > 2)
            {
                powerCache = Capture(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/qh SCHEME_CURRENT", 8000);
                powerCacheAt = DateTime.UtcNow;
            }
            int idx = powerCache.IndexOf(settingGuid, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return -1;
            string slice = powerCache.Substring(idx, Math.Min(900, powerCache.Length - idx));
            Match m = Regex.Match(slice, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
            return m.Success ? Convert.ToInt32(m.Groups[1].Value, 16) : -1;
        }

        static void ApplyPowerAc(string subgroupGuid, string settingGuid, int acValue)
        {
            string exe = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
            int c1 = Run(exe, string.Format(CultureInfo.InvariantCulture, "/setacvalueindex SCHEME_CURRENT {0} {1} {2}", subgroupGuid, settingGuid, acValue), 10000);
            int c2 = Run(exe, "/setactive SCHEME_CURRENT", 10000);
            powerCache = null;
            if (c1 != 0 || c2 != 0) throw new TweakException("powercfg refused the power setting change.");
        }

        static int ReadServiceStartMode(string serviceName)
        {
            int? start = Reg.Int(Hive.Machine, @"SYSTEM\CurrentControlSet\Services\" + serviceName, "Start");
            return start.HasValue ? start.Value : -1;
        }

        static void ApplyServiceStartMode(string serviceName, int startMode, bool runningHint)
        {
            string mode = startMode == 4 ? "disabled" : startMode == 3 ? "demand" : "auto";
            string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
            if (startMode == 2 && Reg.Int(Hive.Machine, @"SYSTEM\CurrentControlSet\Services\" + serviceName, "DelayedAutostart") == 1) mode = "delayed-auto";
            int code = Run(sc, "config \"" + serviceName + "\" start= " + mode, 10000);
            if (code != 0) throw new TweakException("Windows refused the change to service " + serviceName + " (code " + code + ").");
            if (startMode == 4) Run(sc, "stop \"" + serviceName + "\"", 10000);
            else if (runningHint) Run(sc, "start \"" + serviceName + "\"", 10000);
        }

        static int ReadFsutilMode(string behaviorKey)
        {
            string outp = Capture(Path.Combine(Environment.SystemDirectory, "fsutil.exe"), "behavior query " + behaviorKey, 8000);
            Match m = Regex.Match(outp, @"=\s*(\d+)|The registry state is:\s*(\d+)");
            if (!m.Success) return -1;
            string num = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            return int.Parse(num, CultureInfo.InvariantCulture);
        }

        static void ApplyFsutilMode(string behaviorKey, int mode)
        {
            int code = Run(Path.Combine(Environment.SystemDirectory, "fsutil.exe"), "behavior set " + behaviorKey + " " + mode, 10000);
            if (code != 0) throw new TweakException("fsutil could not set " + behaviorKey + " (code " + code + ").");
        }

        static List<string> FindActiveNicGuids()
        {
            var result = new List<string>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    string desc = (nic.Description + " " + nic.Name).ToLowerInvariant();
                    if (desc.Contains("virtualbox") || desc.Contains("hyper-v") || desc.Contains("vethernet") || desc.Contains("vmware")) continue;
                    if (!string.IsNullOrEmpty(nic.Id)) result.Add(nic.Id);
                }
            }
            catch { }
            return result;
        }

        static readonly HashSet<string> ProtectedProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "Memory Compression", "smss", "csrss", "wininit",
            "services", "lsass", "svchost", "dwm", "explorer", "MsMpEng", "NisSrv",
            "SecurityHealthService", "fontdrvhost", "sihost", "ctfmon", "RigTune",
            "Antigravity", "language_server", "TextInputHost", "ShellExperienceHost",
            "StartMenuExperienceHost", "RuntimeBroker", "SearchHost", "conhost",
            "ApplicationFrameHost", "WmiPrvSE", "audiodg", "dasHost", "spoolsv"
        };

        static List<ProcessGroup> ReadRunningProcesses()
        {
            int me = Process.GetCurrentProcess().Id;
            return Native.ProcessMemoryList()
                .Where(p => p.Name.Length > 0 && p.Id > 4 && p.Id != me)
                .Select(p => new { Name = p.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p.Name.Substring(0, p.Name.Length - 4) : p.Name, p.Id, p.PrivateBytes })
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ProcessGroup
                {
                    Name = g.Key,
                    Pids = g.Select(x => x.Id).Distinct().ToArray(),
                    Bytes = g.Sum(x => x.PrivateBytes),
                    Protected = ProtectedProcesses.Contains(g.Key)
                })
                .OrderByDescending(g => g.Bytes)
                .ToList();
        }
    }

    class ProcessGroup
    {
        public string Name;
        public int[] Pids;
        public long Bytes;
        public bool Protected;
    }
}
