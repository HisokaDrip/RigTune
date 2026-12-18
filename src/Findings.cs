using System;
using System.Collections.Generic;
using System.Linq;

namespace RigTune
{
    class Finding
    {
        public Level Level;
        public string Title, Detail;
        public string ActionText;
        public string Page;     // a page in RigTune, or
        public string Target;   // a Windows settings page
        public string Folder;   // for the Disk space page

        public Finding(Level level, string title, string detail) { Level = level; Title = title; Detail = detail; }
        public Finding To(string text, string page) { ActionText = text; Page = page; return this; }
    }

    /// <summary>Everything a scan learned about this PC.</summary>
    class ScanData
    {
        public string Model = "", Processor = "", Windows = "";
        public List<string> Graphics = new List<string>();
        public List<Drive> Drives = new List<Drive>();
        public Native.MemoryStatus Memory;
        public List<MemoryUser> TopMemory = new List<MemoryUser>();
        public List<Native.Display> Displays = new List<Native.Display>();
        public List<string> FailingDisks = new List<string>();
        public List<CleanItem> Clean = new List<CleanItem>();
        public List<StartupItem> Startup = new List<StartupItem>();
        public List<Check> Security = new List<Check>();
        public string DownloadsPath;
        public long DownloadsBytes;

        public Drive SystemDrive { get { return Drives.FirstOrDefault(d => d.Root.Equals(Env.SystemDrive, StringComparison.OrdinalIgnoreCase)); } }
        public long Cleanable { get { return Clean.Where(c => c.Recommended).Sum(c => c.Bytes); } }
    }

    static class Findings
    {
        public static List<Finding> From(ScanData s)
        {
            var list = new List<Finding>();

            foreach (string disk in s.FailingDisks)
                list.Add(new Finding(Level.Bad, disk + " reports a hardware problem", "Back up your files now, then replace the drive."));

            long cleanable = s.Cleanable;
            string cleanText = cleanable > 200L << 20 ? Fmt.Bytes(cleanable) + " can be cleaned up, mostly " + Biggest(s) + "." : "";
            foreach (Drive d in s.Drives)
            {
                if (d.FreeShare >= 0.10) continue;
                string letter = d.Root.TrimEnd('\\');
                string full = "Drive " + letter + " is " + Math.Floor((1 - d.FreeShare) * 100) + "% full";
                if (d == s.SystemDrive)
                    list.Add(new Finding(d.FreeShare < 0.06 ? Level.Bad : Level.Warn, full,
                        "Windows needs room for updates and temporary files, and SSDs slow down when they're nearly full. " + cleanText).To("Clean up", "clean"));
                else
                    list.Add(new Finding(Level.Info, full, Fmt.Bytes(d.Free) + " left.") { ActionText = "See what's on it", Page = "space", Folder = d.Root });
            }
            if (cleanText.Length > 0 && (s.SystemDrive == null || s.SystemDrive.FreeShare >= 0.10))
                list.Add(new Finding(Level.Info, Fmt.Bytes(cleanable) + " can be cleaned up", "Mostly " + Biggest(s) + ".").To("Clean up", "clean"));

            foreach (Native.Display d in s.Displays)
                if (d.MaxHz > d.Hz + 5)
                    list.Add(new Finding(Level.Warn, "Your screen runs at " + d.Hz + " Hz but can do " + d.MaxHz + " Hz",
                        "Motion looks smoother at the higher rate. Pick it under Advanced display.") { ActionText = "Open display settings", Target = "ms-settings:display-advanced" });

            List<Check> bad = s.Security.Where(c => c.Level == Level.Bad).ToList();
            foreach (Check c in bad) list.Add(new Finding(Level.Bad, c.Title, c.Detail).To("Open Security", "security"));
            List<Check> warn = s.Security.Where(c => c.Level == Level.Warn).ToList();
            if (warn.Count == 1) list.Add(new Finding(Level.Warn, warn[0].Title, warn[0].Detail).To("Open Security", "security"));
            else if (warn.Count > 1)
                list.Add(new Finding(Level.Warn, warn.Count + " security warnings", string.Join(". ", warn.Select(c => c.Title)) + ".").To("Open Security", "security"));

            if (s.DownloadsBytes > 20L << 30)
                list.Add(new Finding(Level.Info, "Downloads holds " + Fmt.Bytes(s.DownloadsBytes),
                    "Windows never cleans this folder. Move or delete what you no longer need.") { ActionText = "Look inside", Page = "space", Folder = s.DownloadsPath });

            CleanItem old = s.Clean.FirstOrDefault(c => c.Id == "windowsold");
            if (old != null && old.Bytes > 1L << 30)
                list.Add(new Finding(Level.Info, "Windows.old holds " + Fmt.Bytes(old.Bytes), old.Note).To("Clean up", "clean"));

            List<Tweak> open = Catalog.All.Where(t => t.Suggested && Known.Unavailable(t) == null && !Known.IsOn(t)).ToList();
            if (open.Count > 0)
                list.Add(new Finding(Level.Info, Fmt.Count(open.Count, "recommended setting is", "recommended settings are") + " off",
                    string.Join(". ", open.Select(t => t.Title)) + ".").To("Open Tweaks", "tweaks"));

            if (s.Memory.TotalPhys > 0 && s.Memory.Load >= 80 && s.TopMemory.Count > 1)
                list.Add(new Finding(Level.Info, "Memory is " + s.Memory.Load + "% full",
                    s.TopMemory[0].Name + " and " + s.TopMemory[1].Name + " use the most. Closing one frees more than any tweak can."));

            int starting = s.Startup.Count(i => i.Enabled && !i.Missing);
            if (starting >= 8)
                list.Add(new Finding(Level.Info, starting + " apps start when you sign in", "Switch off the ones you don't need right away.").To("Open Startup", "startup"));

            TimeSpan up = Machine.Uptime();
            if (Machine.RestartPending()) list.Add(new Finding(Level.Info, "Windows is waiting for a restart", "It needs one to finish installing updates."));
            else if (up.TotalDays >= 7) list.Add(new Finding(Level.Info, "Windows has been running for " + (int)up.TotalDays + " days", "A restart clears memory that apps didn't give back."));
            if (Machine.TrimDisabled()) list.Add(new Finding(Level.Warn, "TRIM is off", "SSDs slow down over time without it. Run “fsutil behavior set DisableDeleteNotify 0” as administrator to turn it on."));

            return list.OrderBy(f => f.Level).ToList();
        }

        static string Biggest(ScanData s)
        {
            return string.Join(" and ", s.Clean.Where(c => c.Recommended && c.Bytes > 0).OrderByDescending(c => c.Bytes).Take(2)
                .Select(c => char.ToLowerInvariant(c.Title[0]) + c.Title.Substring(1) + " (" + Fmt.Bytes(c.Bytes) + ")"));
        }

        /// <summary>What is already right, so the overview doesn't only list problems.</summary>
        public static List<string> AlreadyGood(ScanData s)
        {
            var list = Catalog.All.Where(t => t.Group != Catalog.Security && Known.Unavailable(t) == null && Known.IsOn(t)).Select(t => t.Done).ToList();
            if (s.Displays.Count > 0 && s.Displays.All(d => d.MaxHz <= d.Hz + 5)) list.Add("Screen at its highest refresh rate");
            int starting = s.Startup.Count(i => i.Enabled && !i.Missing);
            if (starting < 8) list.Add("Only " + Fmt.Count(starting, "app starts", "apps start") + " at sign-in");
            list.AddRange(s.Security.Where(c => c.Level == Level.Good).Select(c => c.Title));
            return list;
        }
    }
}
