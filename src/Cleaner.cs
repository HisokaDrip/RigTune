using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace RigTune
{
    class CleanRoot
    {
        public string Path;
        public int MinAgeDays;      // keep anything created or changed more recently than this
        public bool RemoveRoot;     // also remove the folder itself, and links inside it (as links, never their targets)
    }

    class CleanItem
    {
        public string Id, Title, Note;
        public bool NeedsAdmin, Recommended, RecycleBin;
        public long RecommendAbove = -1;    // recommended only when bigger than this
        public string OpenFolder;
        public string BusyApp, BusyProcess; // must be closed first
        public List<CleanRoot> Roots = new List<CleanRoot>();

        public long Bytes;
        public int Files;
        public bool Unreadable;

        public bool IsBusy { get { return BusyProcess != null && Process.GetProcessesByName(BusyProcess).Length > 0; } }
    }

    class CleanOutcome
    {
        public long Freed;
        public int Files, InUse, Denied;
        public bool Stopped;
    }

    static class Cleaner
    {
        const long Gigabyte = 1L << 30;

        public static List<CleanItem> Build()
        {
            var list = new List<CleanItem>();
            string local = Env.LocalAppData, roaming = Env.RoamingAppData, win = Env.Windows, data = Env.ProgramData, home = Env.UserProfile;
            string low = Path.Combine(home, @"AppData\LocalLow");

            // TEMP can be pointed at any folder. Only clean one that is named like a temporary folder.
            if (Regex.IsMatch(Path.GetFileName(Env.Temp), "te?mp", RegexOptions.IgnoreCase)) Add(list, new CleanItem
            {
                Id = "usertemp", Recommended = true, Title = "Temporary files",
                Note = "Left behind by apps and installers. Anything from the last 2 days is kept."
            }, 2, Env.Temp);

            Add(list, new CleanItem
            {
                Id = "wintemp", Recommended = true, NeedsAdmin = true, Title = "Windows temporary files",
                Note = "The same, for Windows itself and its services."
            }, 2, win + @"\Temp");

            Add(list, new CleanItem
            {
                Id = "crash", Recommended = true, Title = "App crash reports",
                Note = "Only useful for debugging a crash. Reports from the last week are kept."
            }, 7, local + @"\CrashDumps", local + @"\Microsoft\Windows\WER\ReportArchive", local + @"\Microsoft\Windows\WER\ReportQueue");

            Add(list, new CleanItem
            {
                Id = "syscrash", Recommended = true, NeedsAdmin = true, Title = "Windows crash reports",
                Note = "Memory dumps from blue screens and driver crashes. The last week is kept."
            }, 7, win + @"\Minidump", win + @"\LiveKernelReports", data + @"\Microsoft\Windows\WER\ReportArchive", data + @"\Microsoft\Windows\WER\ReportQueue");

            Add(list, new CleanItem
            {
                Id = "wucache", Recommended = true, NeedsAdmin = true, Title = "Old Windows Update downloads",
                Note = "Installers for updates downloaded more than 10 days ago."
            }, 10, win + @"\SoftwareDistribution\Download");

            Add(list, new CleanItem
            {
                Id = "nvinstall", Recommended = true, Title = "Old NVIDIA driver installers",
                Note = "Driver packages that were downloaded more than 2 weeks ago. The installed driver isn't touched."
            }, 14, NvidiaInstallers(data + @"\NVIDIA Corporation\Downloader").Concat(new[] { Env.SystemDrive + @"NVIDIA\DisplayDriver" }).ToArray());

            Add(list, new CleanItem
            {
                Id = "shaders", RecommendAbove = 10 * Gigabyte, Title = "Graphics shader cache",
                Note = "Games rebuild it, so expect slower loading and some stutter the first time you open each one." +
                    (Directory.Exists(local + @"\NVIDIA\DXCache") || Directory.Exists(low + @"\NVIDIA\PerDriverVersion\DXCache") ? " To stop it growing back, set a limit under Shader Cache Size in NVIDIA Control Panel." : "")
            }, 0, local + @"\NVIDIA\DXCache", local + @"\NVIDIA\GLCache", low + @"\NVIDIA\PerDriverVersion\DXCache", local + @"\D3DSCache",
                  local + @"\AMD\DxCache", local + @"\AMD\DxcCache", local + @"\AMD\GLCache", local + @"\AMD\VkCache", low + @"\AMD\DxCache", low + @"\Intel\ShaderCache");

            Browser(list, "Brave", "brave", local + @"\BraveSoftware\Brave-Browser\User Data");
            Browser(list, "Chrome", "chrome", local + @"\Google\Chrome\User Data");
            Browser(list, "Edge", "msedge", local + @"\Microsoft\Edge\User Data");
            Browser(list, "Vivaldi", "vivaldi", local + @"\Vivaldi\User Data");
            Browser(list, "Opera", "opera", local + @"\Opera Software\Opera Stable");
            Browser(list, "Opera GX", "opera", local + @"\Opera Software\Opera GX Stable");
            Firefox(list, local + @"\Mozilla\Firefox\Profiles");

            Add(list, new CleanItem
            {
                Id = "discord", Title = "Discord cache", BusyApp = "Discord", BusyProcess = "Discord",
                Note = "Saved images and videos. Discord downloads them again when needed."
            }, 0, roaming + @"\discord\Cache", roaming + @"\discord\Code Cache", roaming + @"\discord\GPUCache");

            Add(list, new CleanItem
            {
                Id = "packages", Title = "Developer package caches",
                Note = "npm, pip, NuGet, Yarn and Cargo downloads. They're fetched again when a project needs them."
            }, 0, local + @"\npm-cache\_cacache", local + @"\pip\cache", local + @"\NuGet\v3-cache", local + @"\Yarn\Cache", home + @"\.cargo\registry\cache");

            list.Add(new CleanItem
            {
                Id = "recycle", Title = "Recycle Bin", RecycleBin = true,
                Note = "Permanently deletes everything in it."
            });

            string old = Env.SystemDrive + "Windows.old";
            if (Directory.Exists(old))
            {
                bool onlyUsers = !Directory.Exists(old + @"\Windows");
                var item = new CleanItem
                {
                    Id = "windowsold", NeedsAdmin = true, OpenFolder = old,
                    Title = onlyUsers ? "Old user files in Windows.old" : "Previous version of Windows",
                    Note = onlyUsers
                        ? "Personal files from before Windows was reinstalled. Open the folder and copy out anything you need first."
                        : "Removing it means you can't go back to that version. It can hold old personal files too, so check its Users folder first."
                };
                item.Roots.Add(new CleanRoot { Path = old, RemoveRoot = true });
                list.Add(item);
            }
            return list;
        }

        static void Add(List<CleanItem> list, CleanItem item, int minAgeDays, params string[] folders)
        {
            foreach (string f in folders)
                if (Directory.Exists(f) || item.NeedsAdmin)
                    item.Roots.Add(new CleanRoot { Path = f, MinAgeDays = minAgeDays });
            if (item.Roots.Count > 0) list.Add(item);
        }

        // Each download gets a folder named by its hash. NVIDIA keeps its own settings next to them, so those stay.
        static IEnumerable<string> NvidiaInstallers(string downloader)
        {
            if (!Directory.Exists(downloader)) return new string[0];
            return Directory.GetDirectories(downloader).Where(d => Regex.IsMatch(Path.GetFileName(d), "^([0-9a-fA-F]{32}|latest)$"));
        }

        static void Browser(List<CleanItem> list, string name, string process, string userData)
        {
            if (!Directory.Exists(userData)) return;
            var profiles = new List<string> { userData };
            try { profiles.AddRange(Directory.GetDirectories(userData).Where(d => Directory.Exists(d + @"\Cache") || Directory.Exists(d + @"\Code Cache"))); }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            Add(list, new CleanItem
            {
                Id = "browser-" + name.Replace(" ", "").ToLowerInvariant(), Title = name + " cache", BusyApp = name, BusyProcess = process,
                Note = "Saved copies of pages and images. Passwords, history and sign-ins stay."
            }, 0, profiles.SelectMany(p => new[] { p + @"\Cache", p + @"\Code Cache", p + @"\GPUCache" }).ToArray());
        }

        static void Firefox(List<CleanItem> list, string profiles)
        {
            if (!Directory.Exists(profiles)) return;
            Add(list, new CleanItem
            {
                Id = "browser-firefox", Title = "Firefox cache", BusyApp = "Firefox", BusyProcess = "firefox",
                Note = "Saved copies of pages and images. Passwords, history and sign-ins stay."
            }, 0, Directory.GetDirectories(profiles).Select(p => p + @"\cache2").ToArray());
        }

        // ---------------------------------------------------------------- measuring

        public static void Measure(CleanItem item, CancellationToken stop)
        {
            item.Bytes = 0; item.Files = 0; item.Unreadable = false;
            if (item.RecycleBin) { item.Bytes = Sys.RecycleBinBytes(); return; }
            foreach (CleanRoot root in item.Roots)
                if (!Measure(root.Path, Cutoff(root.MinAgeDays), item, stop)) item.Unreadable = true;
            if (item.RecommendAbove >= 0) item.Recommended = item.Bytes > item.RecommendAbove;
        }

        static bool Measure(string dir, long cutoff, CleanItem item, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var entries = new List<FileEntry>();
            int error = Walker.List(dir, entries);
            if (error != 0) return error == 3; // a missing folder is fine, an unreadable one isn't
            foreach (FileEntry e in entries)
            {
                if (e.IsReparse) continue;
                string path = dir + "\\" + e.Name;
                if (e.IsDirectory) { Measure(path, cutoff, item, stop); continue; }
                if (e.Newest >= cutoff) continue;
                item.Bytes += Walker.SizeOnDisk(path, e);
                item.Files++;
            }
            return true;
        }

        static long Cutoff(int days)
        {
            return days <= 0 ? long.MaxValue : DateTime.UtcNow.AddDays(-days).ToFileTimeUtc();
        }

        // ---------------------------------------------------------------- cleaning

        public static CleanOutcome Clean(CleanItem item, CancellationToken stop, Action<long> progress)
        {
            var outcome = new CleanOutcome();
            string why = Env.Blocked(item.NeedsAdmin, !item.NeedsAdmin);
            if (why != null) throw new TweakException(item.Title + ": " + why + ".");
            if (item.IsBusy) throw new TweakException("Close " + item.BusyApp + " first, then clean its cache.");

            if (item.RecycleBin)
            {
                long before = Sys.RecycleBinBytes();
                if (before > 0 && !Sys.EmptyRecycleBin()) throw new TweakException("Windows couldn't empty the Recycle Bin.");
                outcome.Freed = before - Sys.RecycleBinBytes();
                Log.Write("Cleaned: Recycle Bin, " + Fmt.Bytes(outcome.Freed));
                return outcome;
            }

            foreach (CleanRoot root in item.Roots)
            {
                string real = Native.FinalPath(root.Path);
                if (real == null) continue; // not there
                if (!SafeDelete.IsSafeRoot(real))
                {
                    Log.Write("Refused to clean a protected location: " + root.Path + " -> " + real);
                    continue;
                }
                if (root.RemoveRoot && Env.IsAdmin)
                {
                    Native.EnablePrivilege("SeBackupPrivilege");
                    Native.EnablePrivilege("SeRestorePrivilege");
                }
                long freedBefore = outcome.Freed;
                int filesBefore = outcome.Files;
                try
                {
                    bool empty = Sweep(real, real, Cutoff(root.MinAgeDays), root.RemoveRoot, outcome, stop, progress);
                    if (empty && root.RemoveRoot) SafeDelete.Item(real, Path.GetDirectoryName(real), true);
                }
                catch (OperationCanceledException) { outcome.Stopped = true; }
                Log.Write("Cleaned: " + real + ", " + Fmt.Count(outcome.Files - filesBefore, "file", "files") + ", " + Fmt.Bytes(outcome.Freed - freedBefore) + (outcome.Stopped ? ", stopped early" : ""));
                if (outcome.Stopped) break;
            }
            return outcome;
        }

        /// <summary>Returns true when the folder is empty afterwards.</summary>
        static bool Sweep(string dir, string realRoot, long cutoff, bool links, CleanOutcome outcome, CancellationToken stop, Action<long> progress)
        {
            stop.ThrowIfCancellationRequested();
            var entries = new List<FileEntry>();
            if (Walker.List(dir, entries) != 0) { outcome.Denied++; return false; }
            bool empty = true;
            foreach (FileEntry e in entries)
            {
                string path = dir + "\\" + e.Name;
                if (e.IsReparse)
                {
                    if (!links || SafeDelete.Item(path, realRoot, e.IsDirectory) != DeleteResult.Deleted) empty = false;
                    continue;
                }
                if (e.IsDirectory)
                {
                    bool emptied = Sweep(path, realRoot, cutoff, links, outcome, stop, progress);
                    if (!emptied || e.Newest >= cutoff || SafeDelete.Item(path, realRoot, true) != DeleteResult.Deleted) empty = false;
                    continue;
                }
                if (e.Newest >= cutoff) { empty = false; continue; }
                stop.ThrowIfCancellationRequested();
                long size = Walker.SizeOnDisk(path, e);
                switch (SafeDelete.Item(path, realRoot, false))
                {
                    case DeleteResult.Deleted:
                        outcome.Files++;
                        outcome.Freed += size;
                        if (progress != null) progress(outcome.Freed);
                        break;
                    case DeleteResult.Gone: break;
                    case DeleteResult.InUse: outcome.InUse++; empty = false; break;
                    default: outcome.Denied++; empty = false; break;
                }
            }
            return empty;
        }
    }
}
