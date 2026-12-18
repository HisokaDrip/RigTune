using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace RigTune
{
    enum Level { Bad, Warn, Info, Good }

    class Check
    {
        public string Title, Detail;
        public Level Level;
        public string ActionText, ActionTarget; // a Windows settings page or a file to open
        public Tweak Fix;                       // a setting RigTune can switch on, with its own button

        public Check(string title, Level level, string detail) { Title = title; Level = level; Detail = detail; }
        public Check Link(string text, string target) { ActionText = text; ActionTarget = target; return this; }
        public Check With(Tweak fix) { Fix = fix; return this; }
    }

    /// <summary>Looks at Windows' own protections. It reports; nothing changes unless you press a button.</summary>
    static class SecurityScan
    {
        static DateTime? lastUpdate;
        static bool asked;

        public static List<Check> Run() { asked = false; return Refresh(); }

        /// <summary>The same checks after a setting changed. Asking for the last update takes seconds, so this keeps that answer.</summary>
        public static List<Check> Refresh()
        {
            var list = new List<Check>();
            foreach (Func<IEnumerable<Check>> part in new Func<IEnumerable<Check>>[] { Updates, Antivirus, SmartScreen, Firewall, Accounts, Boot, Encryption, RemoteControl, Network, Explorer })
            {
                try { list.AddRange(part()); }
                catch (Exception ex) { Log.Write("A security check failed (" + part.Method.Name + "): " + ex.Message); }
            }
            return list.OrderBy(c => c.Level).ToList();
        }

        static IEnumerable<Check> Updates()
        {
            Tweak fix = Catalog.Find("winupdate");
            if (!asked) { lastUpdate = LastWindowsUpdate(); asked = true; }
            DateTime? last = lastUpdate;
            int days = last.HasValue ? (int)(DateTime.Now - last.Value).TotalDays : 0;
            string when = last.HasValue ? "The last Windows update went in on " + last.Value.ToString("d MMMM yyyy") + ", " + Fmt.Count(days, "day", "days") + " ago." : "";
            if (!fix.IsOn())
            {
                string why = fix.Unavailable();
                yield return why != null
                    ? new Check("Windows Update", Level.Info, why + ". " + when)
                    : new Check("Windows Update is blocked", Level.Bad, "Policies on this PC stop it getting security updates. " + when + " Allowing them lets Windows download what it missed.").With(fix);
            }
            else if (last.HasValue && days > 45)
                yield return new Check("Windows is behind on updates", Level.Warn, when).Link("Open Windows Update", "ms-settings:windowsupdate").With(Journal.Has("winupdate") ? fix : null);
            else
                yield return new Check("Windows Update", Level.Good, last.HasValue ? when : "Nothing is blocking updates.").With(Journal.Has("winupdate") ? fix : null);
        }

        public static DateTime? LastWindowsUpdate()
        {
            var dates = new List<DateTime>();
            foreach (string s in Machine.Query(@"root\cimv2", "SELECT InstalledOn FROM Win32_QuickFixEngineering", o => o["InstalledOn"] as string))
            {
                DateTime d;
                if (DateTime.TryParse(s, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out d) && d <= DateTime.Now.AddDays(1)) dates.Add(d);
            }
            return dates.Count == 0 ? (DateTime?)null : dates.Max();
        }

        static IEnumerable<Check> Antivirus()
        {
            // productState: bits 12-15 hold on/off, bits 4-7 are set when definitions are out of date.
            var products = Machine.Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct",
                o => new { Name = (string)o["displayName"], State = Convert.ToInt32(o["productState"]) });
            var on = products.Where(p => ((p.State >> 12) & 0xF) == 1).ToList();
            if (on.Count == 0)
            {
                yield return new Check("No antivirus is running", Level.Bad, "Turn Microsoft Defender back on, or check that your antivirus is working.").Link("Open Windows Security", "windowsdefender://threat");
                yield break;
            }
            string names = string.Join(" and ", on.Select(p => p.Name).Distinct());
            if (on.Any(p => (p.State & 0xF0) != 0))
                yield return new Check("Virus definitions are out of date", Level.Warn, names + " is running with old definitions.").Link("Open Windows Security", "windowsdefender://threat");
            else
                yield return new Check("Antivirus", Level.Good, names + " is running and up to date.");

            var defender = Machine.Query(@"root\Microsoft\Windows\Defender", "SELECT IsTamperProtected, RealTimeProtectionEnabled FROM MSFT_MpComputerStatus",
                o => new { Tamper = (bool)o["IsTamperProtected"], Live = (bool)o["RealTimeProtectionEnabled"] }).FirstOrDefault();
            if (defender != null && defender.Live)
                yield return defender.Tamper
                    ? new Check("Tamper protection", Level.Good, "Other programs can't switch Defender off.")
                    : new Check("Tamper protection is off", Level.Warn, "A program with administrator rights could switch Defender off without asking.").Link("Open Windows Security", "windowsdefender://threatsettings");
        }

        static IEnumerable<Check> SmartScreen()
        {
            Tweak fix = Catalog.Find("smartscreen");
            if (fix.IsOn()) yield return new Check("SmartScreen", Level.Good, "Windows warns you before an unknown download runs.").With(Journal.Has(fix.Id) ? fix : null);
            else yield return new Check("SmartScreen is off", Level.Warn, "Windows won't warn you before an unknown or known-bad download runs.").With(fix);
        }

        static IEnumerable<Check> Firewall()
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
            var off = new List<string>();
            if (!(bool)policy.FirewallEnabled(2)) off.Add("private");
            if (!(bool)policy.FirewallEnabled(4)) off.Add("public");
            yield return off.Count == 0
                ? new Check("Firewall", Level.Good, "On for private and public networks.")
                : new Check("The firewall is off", Level.Bad, "It's off for " + string.Join(" and ", off) + " networks. If another firewall is installed, that may be why.").Link("Open Windows Security", "windowsdefender://network");
        }

        static IEnumerable<Check> Accounts()
        {
            const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
            if (Reg.Int(Hive.Machine, path, "EnableLUA") == 0)
                yield return new Check("Administrator prompts are off", Level.Bad, "Every program you open gets full control of this PC.").Link("Open settings", "UserAccountControlSettings.exe");
            else if (Reg.Int(Hive.Machine, path, "ConsentPromptBehaviorAdmin") == 0)
                yield return new Check("Administrator prompts are silenced", Level.Warn, "Programs can take administrator rights without asking you.").Link("Open settings", "UserAccountControlSettings.exe");
            else
                yield return new Check("Administrator prompts", Level.Good, "Windows asks before a program gets administrator rights.");
        }

        static IEnumerable<Check> Boot()
        {
            int? secure = Reg.Int(Hive.Machine, @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
            yield return secure == 1
                ? new Check("Secure Boot", Level.Good, "On. Only trusted software can start before Windows.")
                : new Check("Secure Boot is off", Level.Warn, "You can turn it on in the BIOS setup. Some games with anti-cheat need it.");

            var guard = Machine.Query(@"root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard",
                o => (o["SecurityServicesRunning"] as uint[]) ?? new uint[0]).FirstOrDefault();
            if (guard != null)
                yield return guard.Contains(2u)
                    ? new Check("Memory integrity", Level.Good, "On. It stops malicious drivers loading. Some guides turn it off for a few extra frames per second; RigTune leaves it alone.")
                    : new Check("Memory integrity is off", Level.Info, "It stops malicious drivers loading, and costs some games a little speed.").Link("Open Windows Security", "windowsdefender://coreisolation");
        }

        static IEnumerable<Check> Encryption()
        {
            int state = Sys.OnShellThread(delegate
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                object v = shell.NameSpace(Env.SystemDrive).Self.ExtendedProperty("System.Volume.BitLockerProtection");
                return v == null ? -1 : Convert.ToInt32(v);
            }, -1);
            if (state == -1) yield break;
            yield return state == 1 || state == 3 || state == 5
                ? new Check("Drive encryption", Level.Good, "Drive " + Env.SystemDrive.Substring(0, 2) + " is encrypted.")
                : new Check("Drive " + Env.SystemDrive.Substring(0, 2) + " isn't encrypted", Level.Info, "Anyone who takes the drive out can read your files. Windows Home offers encryption only on some PCs; VeraCrypt is a free alternative.");
        }

        static IEnumerable<Check> RemoteControl()
        {
            if (Reg.Int(Hive.Machine, @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections") == 0)
                yield return new Check("Remote Desktop is on", Level.Warn, "Other computers can sign in to this one over the network.").Link("Open settings", "ms-settings:remotedesktop");

            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "AnyDesk", "AnyDesk" }, { "TeamViewer", "TeamViewer" }, { "TeamViewer_Service", "TeamViewer" }, { "rustdesk", "RustDesk" },
                { "SRService", "Splashtop" }, { "winvnc", "UltraVNC" }, { "tvnserver", "TightVNC" }, { "ScreenConnect.ClientService", "ScreenConnect" },
                { "LogMeIn", "LogMeIn" }, { "remoting_host", "Chrome Remote Desktop" }, { "parsecd", "Parsec" }, { "AweSun", "AweSun" }, { "UltraViewer_Desktop", "UltraViewer" }
            };
            var running = new SortedSet<string>();
            foreach (Process p in Process.GetProcesses())
                using (p) { string name; if (known.TryGetValue(p.ProcessName, out name)) running.Add(name); }
            yield return running.Count == 0
                ? new Check("Remote control apps", Level.Good, "None of the common ones is running.")
                : new Check("Remote control apps are running", Level.Info, string.Join(", ", running) + ". If you didn't set this up, uninstall it.").Link("Open installed apps", "ms-settings:appsfeatures");
        }

        static IEnumerable<Check> Network()
        {
            var away = new Dictionary<string, int>();
            int blocked = 0;
            foreach (string line in File.ReadAllLines(HostsFile))
            {
                string[] parts = line.Split('#')[0].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (IsLocalAddress(parts[0])) { blocked += parts.Length - 1; continue; }
                int n; away.TryGetValue(parts[0], out n);
                away[parts[0]] = n + parts.Length - 1;
            }
            if (away.Count > 0)
            {
                KeyValuePair<string, int> top = away.OrderByDescending(a => a.Value).First();
                yield return new Check("The hosts file redirects websites", Level.Warn,
                    Fmt.Count(away.Values.Sum(), "web address is", "web addresses are") + " sent to " + (away.Count == 1 ? "another server, " + top.Key : away.Count + " other servers, mostly " + top.Key) +
                    ". Game installers and ad blockers do this, and so does malware. If you don't recognise the entries, remove them.").Link("Open hosts file", HostsFile);
            }
            else yield return new Check("Hosts file", Level.Good, blocked > 2 ? "It blocks " + blocked + " addresses and redirects none." : "No websites are redirected.");

            const string inet = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
            if (Reg.Int(Hive.User, inet, "ProxyEnable") == 1)
                yield return new Check("A proxy is set", Level.Warn, "Web traffic goes through " + (Reg.Text(Hive.User, inet, "ProxyServer") ?? "another server") + ". If you didn't set this, turn it off.").Link("Open settings", "ms-settings:network-proxy");

            int? smb1 = Reg.Int(Hive.Machine, @"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start");
            if (smb1.HasValue && smb1.Value != 4)
                yield return new Check("Old file sharing (SMB 1) is on", Level.Warn, "WannaCry spread through it. Turn it off unless an old printer or NAS needs it.").Link("Open Windows features", "optionalfeatures.exe");
        }

        public static string HostsFile { get { return Path.Combine(Env.Windows, @"System32\drivers\etc\hosts"); } }

        static bool IsLocalAddress(string ip)
        {
            System.Net.IPAddress a;
            if (!System.Net.IPAddress.TryParse(ip, out a)) return true; // not an address, so it does nothing
            byte[] b = a.GetAddressBytes();
            if (b.Length == 16) return System.Net.IPAddress.IsLoopback(a) || a.Equals(System.Net.IPAddress.IPv6Any) || a.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
            return b[0] == 127 || b[0] == 0 || b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 169 && b[1] == 254);
        }

        static IEnumerable<Check> Explorer()
        {
            Tweak ext = Catalog.Find("fileext"), auto = Catalog.Find("autoplay");
            yield return ext.IsOn()
                ? new Check("File extensions", Level.Good, "Shown, so a fake such as invoice.pdf.exe is easy to spot.").With(Journal.Has(ext.Id) ? ext : null)
                : new Check("File extensions are hidden", Level.Info, "A program named invoice.pdf.exe would look like invoice.pdf.").With(ext);
            yield return auto.IsOn()
                ? new Check("AutoPlay", Level.Good, "Off. Nothing opens by itself when you plug in a USB drive.").With(Journal.Has(auto.Id) ? auto : null)
                : new Check("AutoPlay is on", Level.Info, "Windows may open a USB drive by itself when you plug it in.").With(auto);
        }
    }
}
