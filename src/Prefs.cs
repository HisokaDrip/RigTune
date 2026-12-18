using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RigTune
{
    /// <summary>RigTune's own settings, kept in a small text file next to the undo file.</summary>
    static class Prefs
    {
        /// <summary>Smooth motion in RigTune's window. On by default, whatever Windows' own animation setting is.</summary>
        public static bool Animations = true;

        /// <summary>The Windows 11 Mica material behind the window.</summary>
        public static bool Backdrop = true;

        /// <summary>The highlight colour: one of Theme.Accents, or "windows" for the colour picked in Windows.</summary>
        public static string Accent = "rigtune";

        static string FilePath { get { return Path.Combine(Env.DataDir, "settings.txt"); } }

        public static void Load()
        {
            Animations = true;
            Backdrop = true;
            Accent = "rigtune";
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    string[] kv = line.Split(new[] { '=' }, 2);
                    if (kv.Length != 2) continue;
                    bool on = kv[1].Trim() != "0";
                    if (kv[0].Trim() == "animations") Animations = on;
                    if (kv[0].Trim() == "backdrop") Backdrop = on;
                    if (kv[0].Trim() == "accent") Accent = kv[1].Trim();
                }
            }
            catch (IOException ex) { Log.Write("Settings not read: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("Settings not read: " + ex.Message); }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Env.DataDir);
                File.WriteAllLines(FilePath, new[] { "animations=" + (Animations ? 1 : 0), "backdrop=" + (Backdrop ? 1 : 0), "accent=" + Accent });
            }
            catch (IOException ex) { Log.Write("Settings not saved: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("Settings not saved: " + ex.Message); }
        }
    }
}
