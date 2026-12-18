using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace RigTune.Ui
{
    class Bindable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            Raise(name);
        }

        /// <summary>An empty name tells the window to read every property again.</summary>
        public void Raise(string name)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    class Command : ICommand
    {
        readonly Action run;
        public Command(Action run) { this.run = run; }
        public bool CanExecute(object parameter) { return true; }
        public void Execute(object parameter) { run(); }
        public event EventHandler CanExecuteChanged { add { } remove { } }
    }

    class NavItem : Bindable
    {
        string badge;
        public string Id { get; set; }
        public string Label { get; set; }
        public string Glyph { get; set; }
        public string Badge { get { return badge; } set { Set(ref badge, value); } }
    }

    /// <summary>An icon, a title, a line of detail and an optional button. Used for findings, checks, undo entries and dialogs.</summary>
    class TextRow
    {
        public string Kind { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public string ActionText { get; set; }
        public ICommand Action { get; set; }
        public bool CanAct { get; set; }
        public string Why { get; set; }
        public bool HasDetail { get { return !string.IsNullOrEmpty(Detail); } }

        public TextRow() { CanAct = true; Detail = ""; }
        public TextRow(Level level, string title, string detail) : this() { Kind = level.ToString(); Title = title; Detail = detail ?? ""; }
    }

    class CleanRow : Bindable
    {
        public readonly CleanItem Item;
        readonly Action changed;
        readonly string blocked;
        bool ticked, busy;

        public CleanRow(CleanItem item, bool busy, Action changed)
        {
            Item = item;
            this.busy = busy;
            blocked = Env.Blocked(item.NeedsAdmin, !item.NeedsAdmin);
            ticked = item.Recommended && CanCheck;
            this.changed = changed;
            if (item.OpenFolder != null) Open = new Command(() => Shell.Open(item.OpenFolder));
        }

        /// <summary>The app that owns these files is running, so they can't be cleaned yet.</summary>
        public bool Busy
        {
            get { return busy; }
            set
            {
                if (busy == value) return;
                busy = value;
                if (busy) ticked = false;
                Raise("");
                changed();
            }
        }

        public string Title { get { return Item.Title; } }
        public string Note { get { return Item.Note; } }
        public bool CanCheck { get { return blocked == null && !busy && Item.Bytes > 0; } }
        public string Status
        {
            get
            {
                if (blocked != null) return Env.PrivateCopy ? "" : blocked; // the banner already explains the private copy
                return busy ? "Close " + Item.BusyApp + " first" : "";
            }
        }
        public string SizeText { get { return Item.Bytes > 0 ? Fmt.Bytes(Item.Bytes) : Item.Unreadable ? "Unknown size" : "Empty"; } }
        public string OpenText { get { return Item.OpenFolder == null ? null : "Open folder"; } }
        public ICommand Open { get; private set; }
        public bool IsChecked { get { return ticked; } set { Set(ref ticked, value); changed(); } }
    }

    class SwitchRow : Bindable
    {
        bool on, can = true, working;
        string status = "";

        public string Title { get; set; }
        public string Note { get; set; }
        public string Cost { get; set; }
        public bool CanToggle { get { return can; } set { Set(ref can, value); } }
        public string Status { get { return status; } set { Set(ref status, value); } }

        /// <summary>Makes the change the person asked for, then calls Show with how things really are.</summary>
        public Func<bool, Task> Flip;

        /// <summary>Set by the window when the switch moves, whether by mouse, keyboard or screen reader.</summary>
        public bool IsOn
        {
            get { return on; }
            set
            {
                if (value == on) return;
                if (working) { Show(on); return; } // still busy with the last change
                on = value;
                Work(value);
            }
        }

        async void Work(bool value)
        {
            working = true;
            await Flip(value);
            working = false;
        }

        // Always announces, so a switch that Windows refused to move snaps back.
        public void Show(bool state) { on = state; Raise("IsOn"); }
        public SwitchRow() { Note = ""; Cost = ""; }
    }

    class TweakGroup
    {
        public string Name { get; set; }
        public List<SwitchRow> Rows { get; set; }
    }

    class SpaceRow : TextRow
    {
        public string Glyph { get; set; }
        public string SizeText { get; set; }
        public bool HasShare { get; set; }
        public GridLength SharePart { get; set; }
        public GridLength RestPart { get; set; }
        public ICommand Reveal { get; set; }
        public string RevealName { get { return "Show " + Title + " in File Explorer"; } }
    }
}
