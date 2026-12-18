using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Windows.Input;
using System.Windows.Media;

namespace RigTune.Ui
{
    // The Settings page, the overview ring and the title bar.
    partial class MainModel
    {
        /// <summary>The window repaints its frame and colours when this fires.</summary>
        public event Action BackdropChanged = delegate { };

        public List<AccentChoice> Accents { get; private set; }

        public bool OnSettings { get { return page == "settings"; } }
        public ICommand OpenDataFolder { get; private set; }

        void InitSettings()
        {
            Accents = new List<AccentChoice>();
            foreach (Theme.Swatch s in Theme.Accents) Accents.Add(new AccentChoice(this, s.Id, s.Name, new SolidColorBrush(s.Sample)));
            Accents.Add(new AccentChoice(this, "windows", "Windows accent colour", null));
            OpenDataFolder = new Command(() =>
            {
                try { Directory.CreateDirectory(Env.DataDir); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                Shell.Open(Env.DataDir);
            });
        }

        public bool AnimationsOn
        {
            get { return Prefs.Animations; }
            set
            {
                if (value == Prefs.Animations) return;
                Prefs.Animations = value;
                Spring.Enabled = value;
                Prefs.Save();
                Raise("AnimationsOn");
            }
        }

        public bool BackdropOn
        {
            get { return Prefs.Backdrop && Chrome.MicaPossible; }
            set
            {
                if (value == Prefs.Backdrop) return;
                Prefs.Backdrop = value;
                Prefs.Save();
                BackdropChanged();
                Raise("BackdropOn");
            }
        }

        public bool CanBackdrop { get { return Chrome.MicaPossible; } }
        public string BackdropStatus { get { return Chrome.MicaPossible ? "" : SystemParametersHighContrast ? "Off in high contrast" : "Needs Windows 11 22H2 or later"; } }
        static bool SystemParametersHighContrast { get { return System.Windows.SystemParameters.HighContrast; } }

        public string AboutText
        {
            get
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                return "RigTune " + v.Major + "." + v.Minor + ". It saves every setting before changing it, so the Undo page can put it back, " +
                       "and it never turns off a Windows protection unless you ask on purpose.\nIts settings, undo file and log are in " + Env.DataDir;
            }
        }

        public string TitleNote { get { return Env.IsAdmin ? "Administrator" : ""; } }

        // ---------------------------------------------------------------- overview ring

        public bool RingReady { get; private set; }
        public int RingOn { get; private set; }
        public int RingTotal { get; private set; }
        public string RingTotalText { get { return RingReady ? "/" + RingTotal : ""; } }
        public string RingLabel
        {
            get
            {
                if (!RingReady) return "Checking settings…";
                if (RingTotal == 0) return "No recommended settings apply to this PC";
                return RingOn == RingTotal ? "Every recommended setting is on" : "recommended settings on";
            }
        }

        /// <summary>Counts recommended settings this PC can use, and how many are already on, by whatever app.</summary>
        void CountRing()
        {
            var usable = Catalog.All.Where(t => t.Suggested && t.Group != Catalog.Security && Known.Unavailable(t) == null).ToList();
            RingTotal = usable.Count;
            RingOn = usable.Count(t => Known.IsOn(t));
            RingReady = true;
        }

        public void AccentPicked()
        {
            foreach (AccentChoice c in Accents) c.Refresh();
            BackdropChanged();
        }
    }

    /// <summary>One colour on the Settings page.</summary>
    class AccentChoice : Bindable
    {
        readonly MainModel model;
        public string Id { get; private set; }
        public string Name { get; private set; }
        public Brush Sample { get; private set; }
        public bool IsWindows { get { return Sample == null; } }

        public AccentChoice(MainModel model, string id, string name, Brush sample)
        {
            this.model = model; Id = id; Name = name;
            if (sample != null) sample.Freeze();
            Sample = sample;
        }

        public bool IsSelected
        {
            get { return Prefs.Accent == Id || (Id == "rigtune" && !Known(Prefs.Accent)); }
            set
            {
                if (!value || Prefs.Accent == Id) return;
                Prefs.Accent = Id;
                Prefs.Save();
                model.AccentPicked();
            }
        }

        static bool Known(string id)
        {
            if (id == "windows") return true;
            foreach (Theme.Swatch s in Theme.Accents) if (s.Id == id) return true;
            return false;
        }

        public void Refresh() { Raise("IsSelected"); }
    }}
