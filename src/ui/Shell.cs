using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace RigTune.Ui
{
    /// <summary>Opens things outside RigTune. Programs are named by full path, because RigTune may be running as administrator.</summary>
    static class Shell
    {
        /// <summary>Replaced in tests, so they never open real windows.</summary>
        public static Action<string, string> Start = delegate(string file, string arguments)
        {
            using (Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })) { }
        };
        /// <summary>Starts a program as administrator. False when the person said no to the Windows prompt.</summary>
        public static Func<string, string, bool> StartElevated = delegate(string file, string arguments)
        {
            try { using (Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true, Verb = "runas" })) return true; }
            catch (Win32Exception ex) { if (ex.NativeErrorCode == 1223) return false; throw; } // 1223: the prompt was cancelled
        };
        public static Action<string> Failed = delegate { };

        /// <summary>Asks where to save a file. Null when the person cancelled.</summary>
        public static Func<string, string, string> PickSave = delegate(string name, string filter)
        {
            var ask = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = filter };
            return ask.ShowDialog() == true ? ask.FileName : null;
        };

        /// <summary>Asks which file to open. Null when the person cancelled.</summary>
        public static Func<string, string> PickOpen = delegate(string filter)
        {
            var ask = new Microsoft.Win32.OpenFileDialog { Filter = filter };
            return ask.ShowDialog() == true ? ask.FileName : null;
        };

        static string Exe { get { return Assembly.GetEntryAssembly().Location; } }

        /// <summary>A folder, a Windows settings page, a Windows tool or a text file.</summary>
        public static void Open(string target)
        {
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !Path.IsPathRooted(target)) Try(Path.Combine(Environment.SystemDirectory, target), "");
            else if (File.Exists(target)) Try(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + target + "\"");
            else if (Path.IsPathRooted(target)) Try(target.TrimEnd('\\') + "\\", ""); // the last backslash makes it a folder, never a program of the same name
            else Try(target, "");
        }

        public static void Reveal(string path) { Try(Explorer, "/select,\"" + path + "\""); }

        static string Explorer { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"); } }

        static void Try(string file, string arguments)
        {
            try { Start(file, arguments); }
            catch (Win32Exception ex)
            {
                Log.Write("Could not open " + file + " " + arguments + ": " + ex.Message);
                Failed("Windows couldn't open that: " + ex.Message);
            }
        }

        /// <summary>Starts RigTune again with administrator rights. False when that didn't happen.</summary>
        public static bool Elevate(string page)
        {
            try { return StartElevated(Exe, "--restart --from " + Env.Sid + " --page " + page); }
            catch (Win32Exception ex)
            {
                Log.Write("Could not restart as administrator: " + ex.Message);
                Failed("Windows couldn't restart RigTune as administrator: " + ex.Message);
                return false;
            }
        }

        /// <summary>Starts RigTune again from the desktop, outside the app that opened it.</summary>
        public static bool ReopenNormally(string page)
        {
            return Sys.OpenFromDesktop(Exe, "--restart --page " + page);
        }
    }
}
