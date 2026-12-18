using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RigTune
{
    class StartupItem
    {
        public string Name, Command, File, Source;
        public Hive Hive;
        public string StatePath, StateName;
        public bool IsStoreApp, Enabled, Locked;

        // Filled in later, because checking signatures takes a moment.
        public string Publisher;
        public bool Missing, Unsigned;

        public bool NeedsAdmin { get { return Hive == Hive.Machine; } }
        public string Id { get { return "startup:" + Hive + ":" + StatePath + ":" + StateName; } }
    }

    /// <summary>
    /// Programs that start when you sign in. Switching one off uses the same flag as Task Manager, so the
    /// entry itself is never deleted and either app can turn it back on.
    /// </summary>
    static class StartupList
    {
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        const string StoreApps = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        public static Func<Dictionary<string, string>> StoreAppNames = ReadStoreAppNames;

        public static List<StartupItem> Load()
        {
            var list = new List<StartupItem>();
            FromRunKey(list, Hive.User, Run, "Run", "Your account");
            FromRunKey(list, Hive.Machine, Run, "Run", "All users");
            FromRunKey(list, Hive.Machine, Run32, "Run32", "All users");
            FromFolder(list, Hive.User, Path.Combine(Env.RoamingAppData, @"Microsoft\Windows\Start Menu\Programs\Startup"), "Your Startup folder");
            FromFolder(list, Hive.Machine, Path.Combine(Env.ProgramData, @"Microsoft\Windows\Start Menu\Programs\Startup"), "Shared Startup folder");
            FromStoreApps(list);
            return list;
        }

        /// <summary>On first, then off, then leftovers of programs that are gone.</summary>
        public static List<StartupItem> Sort(IEnumerable<StartupItem> items)
        {
            return items.OrderBy(i => i.Missing ? 2 : i.Enabled ? 0 : 1).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static void FromRunKey(List<StartupItem> list, Hive hive, string path, string approved, string source)
        {
            foreach (string name in Reg.Names(hive, path))
            {
                string command = Reg.Text(hive, path, name);
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(command)) continue;
                var item = new StartupItem { Name = Tidy(name), Command = command, File = ProgramIn(command), Source = source, Hive = hive, StatePath = Approved + approved, StateName = name };
                item.Enabled = IsEnabled(item);
                list.Add(item);
            }
        }

        static void FromFolder(List<StartupItem> list, Hive hive, string folder, string source)
        {
            string[] files;
            try { files = Directory.GetFiles(folder); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var item = new StartupItem { Name = Path.GetFileNameWithoutExtension(file), Command = file, File = file, Source = source, Hive = hive, StatePath = Approved + "StartupFolder", StateName = name };
                item.Enabled = IsEnabled(item);
                list.Add(item);
            }
        }

        static void FromStoreApps(List<StartupItem> list)
        {
            Dictionary<string, string> names = null;
            foreach (string package in Reg.Keys(Hive.User, StoreApps))
                foreach (string task in Reg.Keys(Hive.User, StoreApps + "\\" + package))
                {
                    string path = StoreApps + "\\" + package + "\\" + task;
                    int? state = Reg.Int(Hive.User, path, "State");
                    if (!state.HasValue) continue;
                    if (names == null) names = StoreAppNames();
                    string name;
                    if (!names.TryGetValue(package, out name)) continue; // left over from an app that's gone
                    list.Add(new StartupItem
                    {
                        Name = name, Command = package, Source = "Store app", Hive = Hive.User, StatePath = path, StateName = "State",
                        IsStoreApp = true, Enabled = state.Value == 2 || state.Value == 4, Locked = state.Value > 2
                    });
                }
        }

        static bool IsEnabled(StartupItem item)
        {
            var flag = Reg.Get(item.Hive, item.StatePath, item.StateName) as byte[];
            return flag == null || flag.Length == 0 || (flag[0] & 1) == 0;
        }

        public static void Set(StartupItem item, bool on)
        {
            string why = Env.Blocked(item.NeedsAdmin, !item.NeedsAdmin);
            if (why != null) throw new TweakException(item.Name + ": " + why + ".");
            if (item.Locked) throw new TweakException(item.Name + " is controlled by a policy on this PC.");
            if (item.Enabled == on) return;

            JournalEntry entry = Journal.Find(item.Id);
            bool first = entry == null;
            if (first)
            {
                entry = new JournalEntry { Id = item.Id, Title = item.Name + " at sign-in", WasOn = item.Enabled, NeedsAdmin = item.NeedsAdmin };
                entry.Values.Add(RegSnapshot.Take(item.Hive, item.StatePath, item.StateName));
                Journal.Put(entry);
            }
            try
            {
                if (entry.WasOn == on)
                {
                    entry.Values[0].Restore();
                    Journal.Remove(item.Id);
                }
                else Write(item, on);
            }
            catch (Exception ex)
            {
                if (first) Journal.Remove(item.Id); // the one write failed, so there is nothing to undo
                Log.Write("Failed: " + item.Name + " at sign-in -> " + (on ? "on" : "off") + ": " + ex.Message);
                if (ex is UnauthorizedAccessException || ex is SecurityException) throw new TweakException("Windows blocked the change to " + item.Name + ". Nothing was changed.");
                throw;
            }
            item.Enabled = on;
            Log.Write((on ? "Starts at sign-in: " : "No longer starts at sign-in: ") + item.Name);
        }

        static void Write(StartupItem item, bool on)
        {
            if (item.IsStoreApp) { Reg.Set(item.Hive, item.StatePath, item.StateName, on ? 2 : 1, RegistryValueKind.DWord); return; }
            var old = Reg.Get(item.Hive, item.StatePath, item.StateName) as byte[];
            byte mark = old != null && old.Length > 0 ? old[0] : (byte)2;
            var flag = new byte[12];
            flag[0] = (byte)(on ? mark & ~1 : mark | 1);
            if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(flag, 4);
            Reg.Set(item.Hive, item.StatePath, item.StateName, flag, RegistryValueKind.Binary);
        }

        /// <summary>Puts back a saved startup flag, and nothing else the undo file might claim.</summary>
        public static void Undo(JournalEntry entry)
        {
            string why = Env.Blocked(entry.NeedsAdmin, !entry.NeedsAdmin);
            if (why != null) throw new TweakException(entry.Title + ": " + why + ".");
            foreach (RegSnapshot v in entry.Values)
            {
                bool flag = v.Path.StartsWith(Approved, StringComparison.OrdinalIgnoreCase) && (!v.Existed || v.Kind == RegistryValueKind.Binary);
                bool store = v.Hive == Hive.User && v.Path.StartsWith(StoreApps + "\\", StringComparison.OrdinalIgnoreCase) && v.Name == "State";
                if (flag || store) v.Restore();
            }
        }

        // ---------------------------------------------------------------- details

        public static void Inspect(StartupItem item)
        {
            if (item.IsStoreApp) return;
            string file = item.File;
            if (file != null && file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) file = Sys.OnShellThread(() => LinkTarget(item.File), null);
            if (string.IsNullOrEmpty(file)) return;
            if (!File.Exists(file)) { item.Missing = true; return; }
            if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                FileVersionInfo about = FileVersionInfo.GetVersionInfo(file);
                item.Publisher = about.CompanyName;
                // The name a program gives itself beats a registry name such as "RtkAudUService". Updaters and
                // script hosts start something else, so their own name would mislead.
                string title = (about.FileDescription ?? "").Trim();
                if (title.Length > 2 && title.Length <= 45 && !item.Source.EndsWith("folder", StringComparison.Ordinal) &&
                    !Regex.IsMatch(title, "^(update|updater|setup|launcher)$|host process|script host|command processor|powershell|shell common", RegexOptions.IgnoreCase))
                    item.Name = title;
            }
            catch (IOException) { }
            // Files inside the Windows folder are signed through catalogs, which the quick check can't see.
            item.Unsigned = !SafeDelete.IsInside(file, Env.Windows) && !Native.IsSigned(file);
        }

        static string LinkTarget(string link)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            return (string)shell.CreateShortcut(link).TargetPath;
        }

        /// <summary>Finds the program in a command line such as "C:\App\app.exe" --quiet.</summary>
        public static string ProgramIn(string command)
        {
            string c = Environment.ExpandEnvironmentVariables(command).Trim();
            if (c.StartsWith("\"", StringComparison.Ordinal))
            {
                int end = c.IndexOf('"', 1);
                return end > 1 ? c.Substring(1, end - 1) : null;
            }
            // Unquoted paths may contain spaces, so try longer and longer pieces.
            for (int i = c.IndexOf(' '); i > 0; i = c.IndexOf(' ', i + 1))
            {
                string piece = c.Substring(0, i);
                if (File.Exists(piece)) return piece;
            }
            if (File.Exists(c)) return c;
            int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? c.Substring(0, exe + 4) : c;
        }

        static string Tidy(string name)
        {
            if (name.StartsWith("MicrosoftEdgeAutoLaunch_", StringComparison.Ordinal)) return "Microsoft Edge";
            if (name.StartsWith("GoogleChromeAutoLaunch_", StringComparison.Ordinal)) return "Google Chrome";
            if (name.Contains(" ") || name.Contains("_") || name.Any(char.IsDigit)) return name;
            // "RobloxPlayerBeta" -> "Roblox Player Beta", but leave "LGHUB" and "EADM" alone.
            var sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) sb.Append(' ');
                sb.Append(name[i]);
            }
            return sb.ToString();
        }

        static Dictionary<string, string> ReadStoreAppNames()
        {
            return Sys.OnShellThread(delegate
            {
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                foreach (dynamic app in shell.NameSpace("shell:AppsFolder").Items())
                {
                    string id = app.Path;
                    int bang = id.IndexOf('!');
                    if (bang > 0 && !names.ContainsKey(id.Substring(0, bang))) names[id.Substring(0, bang)] = app.Name;
                }
                return names;
            }, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }
    }
}
