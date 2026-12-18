using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace RigTune
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Native.SetDefaultDllDirectories(0x800); // System32 only
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);

            // RigTune.exe --report C:\somewhere\report.txt writes the scan to a file without opening the window.
            int report = Array.IndexOf(args, "--report");
            if (report >= 0 && report + 1 < args.Length)
            {
                Env.PrivateCopy = Sys.RunsInPrivateCopy();
                string text = Scan.Report(Scan.Everything(CancellationToken.None));
                if (Env.PrivateCopy) text += Environment.NewLine + "Note: started from inside another app, which sees its own copy of some settings." + Environment.NewLine;
                File.WriteAllText(args[report + 1], text, new UTF8Encoding(true));
                return 0;
            }

            // RigTune.exe --status / --apply recommended|maximum / --undo-all: no window, answers in the terminal.
            if (Cli.Wants(args)) return Command(args);

            string from = Value(args, "--from");
            if (from != null && Env.IsAdmin && from != Env.Sid) Env.OtherUser = true;

            bool first;
            Mutex single;
            try { single = new Mutex(true, @"Local\RigTune-" + Env.Sid, out first); }
            catch (UnauthorizedAccessException) { ShowRunning(); return 0; } // already open as administrator
            using (single)
            {
                if (!first)
                {
                    // When restarting with other rights, the old window needs a moment to close.
                    try { first = single.WaitOne(args.Contains("--restart") ? 8000 : 0); }
                    catch (AbandonedMutexException) { first = true; }
                }
                if (!first) { ShowRunning(); return 0; }
                try { return Open(Value(args, "--page")); }
                finally { single.ReleaseMutex(); }
            }
        }

        // Kept apart so WPF loads only after the start-up settings above are in place.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Open(string page) { return Ui.App.Run(page); }

        static int Command(string[] args)
        {
            Native.AttachConsole(-1); // the terminal RigTune was started from
            Console.WriteLine();
            if (args.Contains("--status") || args.Contains("--help") || args.Contains("/?")) return Cli.Run(args, Console.Out);

            // Changes wait for the window to close, so the two never change the same settings at once.
            bool first;
            using (var single = new Mutex(true, @"Local\RigTune-" + Env.Sid, out first))
            {
                if (!first) { Console.WriteLine("Close RigTune's window first."); return 1; }
                try { return Cli.Run(args, Console.Out); }
                finally { single.ReleaseMutex(); }
            }
        }

        static string Value(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        static void ShowRunning()
        {
            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName("RigTune"))
                using (p)
                    if (p.Id != me && p.MainWindowHandle != IntPtr.Zero)
                    {
                        Native.ShowWindow(p.MainWindowHandle, 9);
                        Native.SetForegroundWindow(p.MainWindowHandle);
                    }
        }
    }
}
