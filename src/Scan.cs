using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RigTune
{
    /// <summary>Reads this PC's state. Never changes anything.</summary>
    static class Scan
    {
        public static void Facts(ScanData s)
        {
            s.Model = Machine.Model();
            s.Processor = Machine.Processor();
            s.Windows = Machine.Windows();
            s.Graphics = Machine.Graphics();
            s.Displays = Native.Displays();
            s.FailingDisks = Machine.FailingDisks();
        }

        public static void Usage(ScanData s)
        {
            s.Drives = Machine.Drives();
            s.Memory = Native.Memory();
            s.TopMemory = Machine.TopMemory(6);
        }

        public static void Cleanable(ScanData s, CancellationToken stop)
        {
            List<CleanItem> items = Cleaner.Build();
            Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop }, i => Cleaner.Measure(i, stop));
            s.Clean = items;
        }

        public static void Downloads(ScanData s, CancellationToken stop)
        {
            s.DownloadsPath = Sys.DownloadsFolder();
            if (s.DownloadsPath == null || !Directory.Exists(s.DownloadsPath)) return;
            var scan = new SpaceScan();
            scan.Run(s.DownloadsPath, stop);
            s.DownloadsBytes = scan.Root.Size;
        }

        public static void StartupApps(ScanData s)
        {
            List<StartupItem> items = StartupList.Load();
            Parallel.ForEach(items, StartupList.Inspect);
            s.Startup = StartupList.Sort(items);
        }

        public static void Security(ScanData s) { s.Security = SecurityScan.Run(); }

        public static ScanData Everything(CancellationToken stop)
        {
            var s = new ScanData();
            Parallel.Invoke(() => Facts(s), () => Usage(s), () => Cleanable(s, stop), () => Downloads(s, stop), () => StartupApps(s), () => Security(s));
            return s;
        }

        /// <summary>The scan as plain text, for saving or sharing.</summary>
        public static string Report(ScanData s)
        {
            var t = new StringBuilder();
            t.AppendLine("RigTune report, " + DateTime.Now.ToString("d MMMM yyyy HH:mm"));
            t.AppendLine();
            t.AppendLine(s.Model);
            t.AppendLine("  " + s.Windows);
            t.AppendLine("  " + s.Processor + ", " + Fmt.Bytes((long)s.Memory.TotalPhys) + " memory, " + string.Join(" + ", s.Graphics));
            foreach (Native.Display d in s.Displays) t.AppendLine("  Screen " + d.Width + " x " + d.Height + " at " + d.Hz + " Hz (highest available: " + d.MaxHz + " Hz)");
            foreach (Drive d in s.Drives) t.AppendLine("  " + d.Root + " " + Fmt.Bytes(d.Free) + " free of " + Fmt.Bytes(d.Total));
            t.AppendLine("  Memory in use: " + s.Memory.Load + "%. " + string.Join(", ", s.TopMemory.Select(m => m.Name + " " + Fmt.Bytes(m.Bytes))));

            Head(t, "NEEDS ATTENTION");
            foreach (Finding f in Findings.From(s)) t.AppendLine("  [" + f.Level + "] " + f.Title + ". " + f.Detail);

            Head(t, "ALREADY GOOD");
            t.AppendLine("  " + string.Join("; ", Findings.AlreadyGood(s)));

            Head(t, "CAN BE CLEANED");
            foreach (CleanItem c in s.Clean)
                t.AppendLine("  " + (c.Recommended ? "[x] " : "[ ] ") + c.Title.PadRight(34) + (c.Unreadable && c.Bytes == 0 ? "needs administrator to measure" : Fmt.Bytes(c.Bytes)));

            Head(t, "TWEAKS");
            foreach (Tweak w in Catalog.All)
                t.AppendLine("  " + w.Title.PadRight(42) + (Known.Unavailable(w) ?? (Known.IsOn(w) ? "on" : "off")) + (w.NeedsAdmin ? "  (administrator)" : ""));

            Head(t, "STARTUP APPS");
            foreach (StartupItem i in s.Startup)
                t.AppendLine("  " + (i.Enabled ? "on   " : "off  ") + i.Name.PadRight(38) + (i.Missing ? "program is missing" : i.Publisher ?? "") + (i.Unsigned ? "  (no digital signature)" : ""));

            Head(t, "SECURITY");
            foreach (Check c in s.Security) t.AppendLine("  [" + c.Level + "] " + c.Title + ". " + c.Detail);
            return t.ToString();
        }

        static void Head(StringBuilder t, string title) { t.AppendLine(); t.AppendLine(title); }
    }
}
