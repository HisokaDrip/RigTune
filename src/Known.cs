using System;
using System.Collections.Generic;

namespace RigTune
{
    /// <summary>
    /// What the last scan read about each setting. Some answers take a Windows tool to read (powercfg, fsutil), so the
    /// scan reads them all once on a background thread and the window uses those answers instead of asking again and
    /// freezing. A change made by RigTune reads its setting again straight away.
    /// </summary>
    static class Known
    {
        sealed class State { public bool On; public string Unavailable, HeldBack; }

        static readonly Dictionary<string, State> states = new Dictionary<string, State>();
        static readonly object Gate = new object();

        /// <summary>Reads every setting again. Slow: call it off the window's thread.</summary>
        public static void ReadAll()
        {
            foreach (Tweak t in Catalog.All) Read(t);
        }

        /// <summary>Reads one setting again.</summary>
        public static void Read(Tweak t) { ReadNow(t); }

        static State ReadNow(Tweak t)
        {
            var s = new State();
            try
            {
                s.Unavailable = t.Unavailable();
                s.On = t.IsOn();
                s.HeldBack = s.On ? null : t.HeldBack();
            }
            catch (Exception ex)
            {
                Log.Write("Couldn't read " + t.Id + ": " + ex.Message);
                lock (Gate) states.Remove(t.Id);
                throw;
            }
            lock (Gate) states[t.Id] = s;
            return s;
        }

        static State Get(Tweak t)
        {
            State s;
            lock (Gate) if (states.TryGetValue(t.Id, out s)) return s;
            return ReadNow(t); // not read yet: ask Windows now
        }

        public static bool IsOn(Tweak t) { return Get(t).On; }
        public static string Unavailable(Tweak t) { return Get(t).Unavailable; }
        public static string HeldBack(Tweak t) { return Get(t).HeldBack; }

        /// <summary>Why the setting can't be switched right now, or null when it can.</summary>
        public static string WhyNot(Tweak t) { return Unavailable(t) ?? Env.Blocked(t.NeedsAdmin, t.UserScope); }

        public static void ForgetAll() { lock (Gate) states.Clear(); }
    }
}
