using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RigTune
{
    class Drive
    {
        public string Root;
        public long Total, Free;
        public double FreeShare { get { return Total == 0 ? 1 : (double)Free / Total; } }
    }

    class MemoryUser
    {
        public string Name;
        public long Bytes;
    }

    /// <summary>Facts about this PC. Nothing here changes anything.</summary>
    static class Machine
    {
        public static readonly int Build = ReadBuild();
        public static bool IsWindows11 { get { return Build >= 22000; } }

        static int ReadBuild()
        {
            int n;
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                return k != null && int.TryParse(k.GetValue("CurrentBuild") as string, out n) ? n : 0;
        }

        public static string Windows()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                string name = (k.GetValue("ProductName") as string ?? "Windows");
                if (IsWindows11) name = name.Replace("Windows 10", "Windows 11"); // Windows 11 still reports the old name here
                return name + " " + (k.GetValue("DisplayVersion") as string ?? "") + " (build " + Build + "." + k.GetValue("UBR") + ")";
            }
        }

        public static string Model()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            {
                string maker = k == null ? "" : k.GetValue("SystemManufacturer") as string ?? "";
                string model = k == null ? "" : k.GetValue("SystemProductName") as string ?? "";
                if (model.Length == 0 || Regex.IsMatch(model, "filled by|product name|default string", RegexOptions.IgnoreCase)) return Environment.MachineName;
                if (maker.StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase)) maker = "MSI";
                maker = Regex.Replace(maker, @"[,.]?\s*(Inc|Ltd|Corporation|Corp|Co)\b.*$", "", RegexOptions.IgnoreCase).Trim();
                return maker.Length == 0 || model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? model : maker + " " + model;
            }
        }

        public static string Processor()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                string name = k == null ? "" : k.GetValue("ProcessorNameString") as string ?? "";
                name = Regex.Replace(name, @"\((R|TM)\)|\bCPU\b|@.*$|^\d+th Gen\s*|\s\d+-Core Processor", "", RegexOptions.IgnoreCase);
                return Regex.Replace(name, @"\s+", " ").Trim();
            }
        }

        public static List<string> Graphics()
        {
            return Query(@"root\cimv2", "SELECT Name FROM Win32_VideoController", o => (string)o["Name"])
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => Regex.Replace(n, @"\((R|TM)\)", "").Trim()).Distinct().ToList();
        }

        public static List<T> Query<T>(string scope, string query, Func<ManagementObject, T> read)
        {
            var list = new List<T>();
            try
            {
                using (var search = new ManagementObjectSearcher(scope, query))
                using (ManagementObjectCollection found = search.Get())
                    foreach (ManagementObject o in found) using (o) list.Add(read(o));
            }
            catch (ManagementException ex) { Log.Write("Query failed: " + query + ": " + ex.Message); }
            catch (UnauthorizedAccessException) { }
            catch (System.Runtime.InteropServices.COMException ex) { Log.Write("Query failed: " + query + ": " + ex.Message); }
            return list;
        }

        public static List<Drive> Drives()
        {
            var list = new List<Drive>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed) continue;
                try { if (d.IsReady) list.Add(new Drive { Root = d.Name, Total = d.TotalSize, Free = d.AvailableFreeSpace }); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return list;
        }

        public static List<MemoryUser> TopMemory(int count)
        {
            return Native.ProcessMemoryList().Where(p => p.Name.Length > 0).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => new { Name = g.Key, Bytes = g.Sum(p => p.PrivateBytes), Id = g.OrderByDescending(p => p.PrivateBytes).First().Id })
                .OrderByDescending(g => g.Bytes).Take(count).ToList()
                .Select(g => new MemoryUser { Name = FriendlyName(g.Name, g.Id), Bytes = g.Bytes }).ToList();
        }

        static string FriendlyName(string process, int id)
        {
            switch (process.ToLowerInvariant())
            {
                case "svchost.exe": return "Windows services";
                case "memory compression": return "Compressed memory";
                case "msmpeng.exe": return "Microsoft Defender";
                case "msedgewebview2.exe": return "WebView2 (inside other apps)";
                case "explorer.exe": return "File Explorer and taskbar";
            }
            string path = Native.ProcessPath(id);
            if (path != null)
            {
                try
                {
                    string text = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrEmpty(text) && text.Length <= 40) return text.Trim();
                }
                catch (IOException) { }
            }
            return process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process.Substring(0, process.Length - 4) : process;
        }

        public static TimeSpan Uptime() { return TimeSpan.FromMilliseconds(Native.GetTickCount64()); }

        public static bool RestartPending()
        {
            return Reg.KeyExists(Hive.Machine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")
                || Reg.KeyExists(Hive.Machine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        }

        public static bool TrimDisabled()
        {
            return Reg.Int(Hive.Machine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "DisableDeleteNotification") == 1;
        }

        /// <summary>Names of drives that report a problem with themselves.</summary>
        public static List<string> FailingDisks()
        {
            return Query(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, HealthStatus FROM MSFT_PhysicalDisk",
                o => Convert.ToInt32(o["HealthStatus"]) == 1 || Convert.ToInt32(o["HealthStatus"]) == 2 ? (string)o["FriendlyName"] : null)
                .Where(n => n != null).ToList();
        }

        static bool? managed;

        /// <summary>Joined to a work or school network, where settings may be locked on purpose.</summary>
        public static bool IsManaged()
        {
            if (managed.HasValue) return managed.Value;
            bool result = Query(@"root\cimv2", "SELECT PartOfDomain FROM Win32_ComputerSystem", o => (bool)o["PartOfDomain"]).Any(x => x);
            const string enrollments = @"SOFTWARE\Microsoft\Enrollments";
            if (!result) result = Reg.Keys(Hive.Machine, enrollments).Any(k => Reg.Text(Hive.Machine, enrollments + "\\" + k, "ProviderID") == "MS DM Server");
            managed = result;
            return result;
        }
    }
}
