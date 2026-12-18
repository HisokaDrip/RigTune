using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace RigTune.Ui
{
    // The Disk space page. It only looks; deleting is left to File Explorer.
    partial class MainModel
    {
        const int MostRows = 200;

        /// <summary>The window scrolls the list back to the top when this fires.</summary>
        public event Action SpaceMoved = delegate { };

        SpaceScan space;
        Folder here;
        bool byFile;
        int unreadable;
        string spaceStatus = "Pick a drive or folder to see what takes up room.";
        CancellationTokenSource spaceStop;

        public List<TextRow> SpaceTargets { get; private set; }
        public List<SpaceRow> SpaceRows { get; private set; }
        public List<TextRow> Crumbs { get; private set; }
        public bool HasSpace { get { return space != null; } }
        public string SpaceStatus { get { return spaceStatus; } }
        public bool HasSpaceStatus { get { return !string.IsNullOrEmpty(spaceStatus); } }
        public ICommand SpaceMode { get; private set; }
        public string SpaceModeButton { get { return byFile ? "Show folders" : "Show largest files"; } }

        void BuildSpaceTargets()
        {
            var list = new List<TextRow>();
            foreach (Drive d in data.Drives) list.Add(Target("Drive " + d.Root.TrimEnd('\\'), d.Root));
            list.Add(Target("Your files", Env.UserProfile));
            string downloads = data.DownloadsPath ?? Sys.DownloadsFolder();
            if (downloads != null) list.Add(Target("Downloads", downloads));
            list.Add(new TextRow { Title = "Installed apps", Action = new Command(() => Shell.Open("ms-settings:appsfeatures")) });
            SpaceTargets = list;
        }

        TextRow Target(string title, string path) { return new TextRow { Title = title, Action = new Command(() => ScanSpace(path)) }; }

        public async void ScanSpace(string path) { await ScanSpaceAsync(path); }

        public async Task ScanSpaceAsync(string path)
        {
            if (spaceStop != null) spaceStop.Cancel();
            var stop = new CancellationTokenSource();
            spaceStop = stop;

            var scan = new SpaceScan();
            space = null; here = null; byFile = false;
            SpaceRows = new List<SpaceRow>();
            Crumbs = new List<TextRow>();
            Action tell = delegate
            {
                spaceStatus = "Reading " + path + "   " + Fmt.Count(scan.FilesSoFar, "file", "files") + ", " + Fmt.Bytes(scan.BytesSoFar) + " so far";
                Raise("SpaceStatus");
            };
            tell();
            Raise("");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += delegate { if (spaceStop == stop) tell(); };
            timer.Start();

            int closed = 0;
            string error = null;
            try { await Task.Run(() => { scan.Run(path, stop.Token); closed = Unreadable(scan.Root); }); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { error = ex.GetBaseException().Message; Log.Write("Disk space scan failed for " + path + ": " + ex); }
            timer.Stop();
            if (spaceStop != stop || stop.IsCancellationRequested) return; // a newer scan took over

            if (error != null || scan.Root.Unreadable)
            {
                spaceStatus = "RigTune can't read " + path + (error != null ? ": " + error : Env.IsAdmin ? "." : ". It may need administrator rights.");
                Raise("");
                return;
            }
            unreadable = closed;
            space = scan;
            ShowFolder(scan.Root);
        }

        static int Unreadable(Folder f) { return (f.Unreadable ? 1 : 0) + f.Folders.Sum(c => Unreadable(c)); }

        void ShowFolder(Folder folder)
        {
            here = folder;
            byFile = false;
            string path = folder.FullPath;
            var rows = new List<SpaceRow>();
            foreach (Folder f in folder.Folders)
            {
                Folder target = f;
                SpaceRow row = Row("", f.Name, f.Unreadable && f.Size == 0 ? "Needs administrator rights to look inside" : Fmt.Count(f.Files, "file", "files"), f.Size, f.FullPath);
                row.CanAct = f.Size > 0;
                row.Action = new Command(() => ShowFolder(target));
                rows.Add(row);
            }
            long listed = folder.Folders.Sum(f => f.Size);
            foreach (BigFile b in space.LargestFiles.Where(b => string.Equals(Path.GetDirectoryName(b.Path), path.TrimEnd('\\') + (path.Length <= 3 ? "\\" : ""), StringComparison.OrdinalIgnoreCase)))
            {
                rows.Add(FileRow(b, false));
                listed += b.Size;
            }
            rows = rows.OrderByDescending(r => r.SharePart.Value).Take(MostRows).ToList();
            if (folder.Size - listed > 0)
            {
                SpaceRow rest = Row("", "Everything smaller", "", folder.Size - listed, path);
                rest.CanAct = false;
                rest.Reveal = new Command(() => Shell.Open(path));
                rows.Add(rest);
            }
            Show(rows, rows.Count == 0 ? "This folder is empty." : null);
        }

        void SwitchSpaceMode()
        {
            if (space == null) return;
            if (byFile) { ShowFolder(here); return; }
            byFile = true;
            string under = here.FullPath;
            List<SpaceRow> rows = space.LargestFiles.Where(b => SafeDelete.IsInside(b.Path, under)).Take(MostRows).Select(b => FileRow(b, true)).ToList();
            Show(rows, rows.Count == 0 ? "No file here is larger than 50 MB." : null);
        }

        void Show(List<SpaceRow> rows, string note)
        {
            SpaceRows = rows;
            var crumbs = new List<TextRow>();
            for (Folder f = here; f != null; f = f.Parent)
            {
                Folder target = f;
                crumbs.Insert(0, new TextRow { Title = f.Name, Detail = f.Parent == null ? "" : "below", Action = new Command(() => ShowFolder(target)) });
            }
            Crumbs = crumbs;
            spaceStatus = note ?? (unreadable > 0 && !Env.IsAdmin ? "Windows keeps " + Fmt.Count(unreadable, "folder", "folders") + " closed without administrator rights, so the real total is a bit higher." : null);
            Raise("");
            SpaceMoved();
        }

        SpaceRow FileRow(BigFile b, bool withFolder)
        {
            string when = "Changed " + b.Modified.ToString("d MMM yyyy");
            SpaceRow row = Row("", Path.GetFileName(b.Path), withFolder ? Path.GetDirectoryName(b.Path) + "   " + when : when, b.Size, b.Path);
            row.Action = new Command(() => Shell.Reveal(b.Path));
            return row;
        }

        SpaceRow Row(string glyph, string title, string detail, long size, string path)
        {
            double share = here.Size == 0 ? 0 : Math.Min(1, (double)size / here.Size);
            return new SpaceRow
            {
                Glyph = glyph, Title = title, Detail = detail, SizeText = Fmt.Bytes(size), HasShare = true,
                SharePart = new GridLength(share, GridUnitType.Star), RestPart = new GridLength(1 - share, GridUnitType.Star),
                Reveal = new Command(() => Shell.Reveal(path))
            };
        }
    }
}
