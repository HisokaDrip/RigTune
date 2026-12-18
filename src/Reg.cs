using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace RigTune
{
    enum Hive { User, Machine }

    static class Reg
    {
        static RegistryKey Base(Hive hive, ref string path)
        {
            string prefix = hive == Hive.User ? Env.UserHivePrefix : Env.MachineHivePrefix;
            if (prefix != null)
            {
                path = prefix + "\\" + path;
                return RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            }
            return RegistryKey.OpenBaseKey(hive == Hive.User ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);
        }

        static T Read<T>(Hive hive, string path, Func<RegistryKey, T> read, T missing)
        {
            try
            {
                using (RegistryKey b = Base(hive, ref path))
                using (RegistryKey k = b.OpenSubKey(path, false))
                    return k == null ? missing : read(k);
            }
            catch (SecurityException) { return missing; }
            catch (UnauthorizedAccessException) { return missing; }
            catch (IOException) { return missing; }
        }

        public static object Get(Hive hive, string path, string name)
        {
            return Read<object>(hive, path, k => k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), null);
        }

        public static int? Int(Hive hive, string path, string name)
        {
            object v = Get(hive, path, name);
            return v is int ? (int?)(int)v : null;
        }

        public static string Text(Hive hive, string path, string name) { return Get(hive, path, name) as string; }
        public static bool KeyExists(Hive hive, string path) { return Read(hive, path, k => true, false); }
        public static string[] Names(Hive hive, string path) { return Read(hive, path, k => k.GetValueNames(), new string[0]); }
        public static string[] Keys(Hive hive, string path) { return Read(hive, path, k => k.GetSubKeyNames(), new string[0]); }

        public static void Set(Hive hive, string path, string name, object data, RegistryValueKind kind)
        {
            using (RegistryKey b = Base(hive, ref path))
            using (RegistryKey k = b.CreateSubKey(path))
                k.SetValue(name, data, kind);
        }

        public static void Delete(Hive hive, string path, string name)
        {
            using (RegistryKey b = Base(hive, ref path))
            using (RegistryKey k = b.OpenSubKey(path, true))
                if (k != null) k.DeleteValue(name, false);
        }

        /// <summary>Removes a key only when nothing is left in it.</summary>
        public static void DeleteKeyIfEmpty(Hive hive, string path)
        {
            using (RegistryKey b = Base(hive, ref path))
            {
                using (RegistryKey k = b.OpenSubKey(path, false))
                    if (k == null || k.ValueCount > 0 || k.SubKeyCount > 0) return;
                b.DeleteSubKey(path, false);
            }
        }
    }

    /// <summary>One registry value exactly as it was before RigTune touched it.</summary>
    class RegSnapshot
    {
        public Hive Hive;
        public string Path, Name;
        public bool Existed;
        public string Already = ""; // the part of Path that was there before, so undo can remove the keys that weren't
        public RegistryValueKind Kind = RegistryValueKind.Unknown;
        public object Data;

        public static RegSnapshot Take(Hive hive, string path, string name)
        {
            var s = new RegSnapshot();
            s.Hive = hive; s.Path = path; s.Name = name;
            s.Already = path;
            while (s.Already.Length > 0 && !Reg.KeyExists(hive, s.Already)) s.Already = Parent(s.Already);
            s.Data = Reg.Get(hive, path, name);
            s.Existed = s.Data != null;
            if (s.Existed) s.Kind = KindOf(hive, path, name);
            return s;
        }

        static RegistryValueKind KindOf(Hive hive, string path, string name)
        {
            string prefix = hive == Hive.User ? Env.UserHivePrefix : Env.MachineHivePrefix;
            RegistryHive root = prefix != null || hive == Hive.User ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
            using (RegistryKey b = RegistryKey.OpenBaseKey(root, RegistryView.Registry64))
            using (RegistryKey k = b.OpenSubKey(prefix != null ? prefix + "\\" + path : path, false))
                return k.GetValueKind(name);
        }

        public void Restore()
        {
            if (Existed) { Reg.Set(Hive, Path, Name, Data, Kind); return; }
            Reg.Delete(Hive, Path, Name);
            for (string p = Path; p.Length > Already.Length && Path.StartsWith(Already, StringComparison.OrdinalIgnoreCase); p = Parent(p)) Reg.DeleteKeyIfEmpty(Hive, p);
        }

        static string Parent(string path)
        {
            int slash = path.LastIndexOf('\\');
            return slash < 0 ? "" : path.Substring(0, slash);
        }

        public XElement ToXml()
        {
            var x = new XElement("value",
                new XAttribute("hive", Hive), new XAttribute("path", Path), new XAttribute("name", Name),
                new XAttribute("existed", Existed), new XAttribute("already", Already));
            if (!Existed) return x;
            x.Add(new XAttribute("kind", Kind));
            if (Data is byte[]) x.Value = Convert.ToBase64String((byte[])Data);
            else if (Data is string[]) foreach (string line in (string[])Data) x.Add(new XElement("line", line));
            else x.Value = Convert.ToString(Data, CultureInfo.InvariantCulture);
            return x;
        }

        public static RegSnapshot FromXml(XElement x)
        {
            var s = new RegSnapshot();
            s.Hive = (Hive)Enum.Parse(typeof(Hive), (string)x.Attribute("hive"));
            s.Path = (string)x.Attribute("path");
            s.Name = (string)x.Attribute("name");
            s.Existed = (bool)x.Attribute("existed");
            s.Already = (string)x.Attribute("already");
            if (!s.Existed) return s;
            s.Kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), (string)x.Attribute("kind"));
            switch (s.Kind)
            {
                case RegistryValueKind.DWord: s.Data = int.Parse(x.Value, CultureInfo.InvariantCulture); break;
                case RegistryValueKind.QWord: s.Data = long.Parse(x.Value, CultureInfo.InvariantCulture); break;
                case RegistryValueKind.Binary: s.Data = Convert.FromBase64String(x.Value); break;
                case RegistryValueKind.MultiString: s.Data = x.Elements("line").Select(l => l.Value).ToArray(); break;
                default: s.Data = x.Value; break;
            }
            return s;
        }
    }

    class JournalEntry
    {
        public string Id, Title;
        public DateTime When = DateTime.Now;
        public bool WasOn, NeedsAdmin;
        public List<RegSnapshot> Values = new List<RegSnapshot>();
        public Dictionary<string, string> Extra = new Dictionary<string, string>();
    }

    /// <summary>
    /// Saves what each setting looked like before RigTune first changed it, so it can be put back exactly.
    /// </summary>
    static class Journal
    {
        static readonly object Gate = new object();

        public static string FilePath { get { return Path.Combine(Env.DataDir, "undo.xml"); } }

        /// <summary>For showing on screen. Empty when the file can't be opened right now.</summary>
        public static List<JournalEntry> Load()
        {
            try { return Read(); }
            catch (IOException ex) { Log.Write("Undo file is not readable right now: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Write("Undo file is not readable: " + ex.Message); }
            return new List<JournalEntry>();
        }

        /// <summary>Throws when the file is there but can't be opened, so old settings are never overwritten unseen.</summary>
        static List<JournalEntry> Read()
        {
            lock (Gate)
            {
                var list = new List<JournalEntry>();
                if (!File.Exists(FilePath)) return list;
                string text = File.ReadAllText(FilePath);
                try
                {
                    foreach (XElement x in XDocument.Parse(text, LoadOptions.PreserveWhitespace).Root.Elements("entry"))
                    {
                        var e = new JournalEntry();
                        e.Id = (string)x.Attribute("id");
                        e.Title = (string)x.Attribute("title");
                        e.When = (DateTime)x.Attribute("when");
                        e.WasOn = (bool)x.Attribute("wasOn");
                        e.NeedsAdmin = (bool)x.Attribute("admin");
                        e.Values = x.Elements("value").Select(RegSnapshot.FromXml).ToList();
                        foreach (XElement extra in x.Elements("extra")) e.Extra[(string)extra.Attribute("key")] = extra.Value;
                        list.Add(e);
                    }
                }
                catch (Exception ex)
                {
                    // Keep a damaged file for inspection instead of overwriting the only record of the old settings.
                    string aside = FilePath + ".damaged-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                    File.Move(FilePath, aside);
                    Log.Write("Undo file could not be read and was moved to " + aside + ": " + ex.Message);
                    list.Clear();
                }
                return list;
            }
        }

        static void Save(List<JournalEntry> entries)
        {
            Directory.CreateDirectory(Env.DataDir);
            var doc = new XDocument(new XElement("journal", new XAttribute("version", 1),
                entries.Select(e => new XElement("entry",
                    new XAttribute("id", e.Id), new XAttribute("title", e.Title), new XAttribute("when", e.When),
                    new XAttribute("wasOn", e.WasOn), new XAttribute("admin", e.NeedsAdmin),
                    e.Values.Select(v => v.ToXml()),
                    e.Extra.Select(p => new XElement("extra", new XAttribute("key", p.Key), p.Value))))));
            string next = FilePath + ".new";
            using (XmlWriter w = XmlWriter.Create(next, new XmlWriterSettings { Indent = true, NewLineHandling = NewLineHandling.Entitize })) doc.Save(w);
            if (File.Exists(FilePath)) File.Replace(next, FilePath, null);
            else File.Move(next, FilePath);
        }

        public static JournalEntry Find(string id) { return Read().FirstOrDefault(e => e.Id == id); }
        public static bool Has(string id) { return Load().Any(e => e.Id == id); }

        /// <summary>Saves more about a change already in the file, without moving it in the undo order.</summary>
        public static void Update(JournalEntry entry)
        {
            lock (Gate)
            {
                List<JournalEntry> all = Read();
                int at = all.FindIndex(e => e.Id == entry.Id);
                if (at < 0) return;
                all[at] = entry;
                Save(all);
            }
        }

        public static void Put(JournalEntry entry)
        {
            lock (Gate)
            {
                List<JournalEntry> all = Read();
                all.RemoveAll(e => e.Id == entry.Id);
                all.Add(entry);
                Save(all);
            }
        }

        public static void Remove(string id)
        {
            lock (Gate)
            {
                List<JournalEntry> all = Read();
                if (all.RemoveAll(e => e.Id == id) > 0) Save(all);
            }
        }
    }
}
