using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RigTune
{
    /// <summary>Named sets of settings, and settings saved to a file to load on another PC.</summary>
    static class Presets
    {
        public const string Recommended = "recommended", Maximum = "maximum";

        /// <summary>
        /// What a preset turns on. Never a security setting and never one that weakens a protection: those only
        /// change on their own switch.
        /// </summary>
        public static List<Tweak> Pick(string preset)
        {
            Func<Tweak, bool> wanted = preset == Maximum ? (Func<Tweak, bool>)(t => true) : t => t.Recommended;
            List<Tweak> picked = Catalog.All.Where(t => Portable(t) && wanted(t)).ToList();
            if (PowerMode.BestOverrides(picked)) picked.RemoveAll(t => t is PowerModeTweak); // it would undo stronger settings from the same preset
            return picked;
        }

        const string Header = "RigTune settings 1";

        /// <summary>Every setting this PC can use, on or off, one per line.</summary>
        public static string Save()
        {
            var text = new StringBuilder(Header + Environment.NewLine);
            foreach (Tweak t in Catalog.All.Where(Portable))
                if (Known.Unavailable(t) == null) text.AppendLine((Known.IsOn(t) ? "on " : "off ") + t.Id);
            return text.ToString();
        }

        static bool Portable(Tweak t) { return t.Group != Catalog.Security && !t.Weakens; }

        /// <summary>
        /// The changes that would make this PC match a saved file. Settings it doesn't know, security settings and
        /// ones that weaken a protection are ignored, whatever the file says.
        /// </summary>
        public static List<KeyValuePair<Tweak, bool>> Changes(string text)
        {
            string[] lines = text.Replace("\r", "").Split('\n');
            if (lines.Length == 0 || lines[0].Trim() != Header) throw new InvalidDataException("This isn't a file RigTune saved its settings in.");
            var changes = new List<KeyValuePair<Tweak, bool>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in lines.Skip(1))
            {
                string[] parts = raw.Trim().Split(new[] { ' ' }, 2);
                if (parts.Length != 2 || (parts[0] != "on" && parts[0] != "off")) continue;
                Tweak t = Catalog.Find(parts[1].Trim());
                if (t == null || !Portable(t) || !seen.Add(t.Id) || Known.Unavailable(t) != null) continue;
                bool on = parts[0] == "on";
                if (Known.IsOn(t) != on) changes.Add(new KeyValuePair<Tweak, bool>(t, on));
            }
            // A file from a PC where the two get along: here Best performance would only be switched off again by the next change.
            if (PowerMode.BestOverrides(changes.Where(c => c.Value).Select(c => c.Key))) changes.RemoveAll(c => c.Value && c.Key is PowerModeTweak);
            return changes;
        }

        public static string Describe(KeyValuePair<Tweak, bool> change)
        {
            return (change.Value ? "Turn on: " : "Turn off: ") + change.Key.Title;
        }

        public static string FileName { get { return "RigTune settings " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".txt"; } }
    }
}
