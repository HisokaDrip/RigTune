using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RigTune
{
    class Folder
    {
        public string Name;
        public Folder Parent;
        public long Size;
        public int Files;
        public bool Unreadable;
        public List<Folder> Folders = new List<Folder>();

        public string FullPath
        {
            get
            {
                if (Parent == null) return Name;
                string parent = Parent.FullPath;
                return parent.EndsWith("\\", StringComparison.Ordinal) ? parent + Name : parent + "\\" + Name;
            }
        }
    }

    class BigFile
    {
        public string Path;
        public long Size;
        public DateTime Modified;
    }

    /// <summary>Adds up what every folder on a drive takes. Read-only.</summary>
    class SpaceScan
    {
        const long SmallFolder = 1L << 20, LargeFile = 50L << 20;

        public Folder Root;
        public List<BigFile> LargestFiles = new List<BigFile>();

        long bytes;
        int files;
        CancellationToken stop;
        ParallelOptions options;

        public long BytesSoFar { get { return Interlocked.Read(ref bytes); } }
        public int FilesSoFar { get { return files; } }

        public void Run(string path, CancellationToken stop)
        {
            this.stop = stop;
            options = new ParallelOptions { CancellationToken = stop, MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) };
            var root = new Folder { Name = path };
            Walk(root, path.TrimEnd('\\'), 0);
            LargestFiles = LargestFiles.OrderByDescending(f => f.Size).ToList();
            Root = root;
        }

        void Walk(Folder folder, string path, int depth)
        {
            stop.ThrowIfCancellationRequested();
            var entries = new List<FileEntry>();
            if (Walker.List(path, entries) != 0) { folder.Unreadable = true; return; }

            var below = new List<Folder>();
            foreach (FileEntry e in entries)
            {
                if (e.IsLink) continue; // counted where it really is
                if (e.IsDirectory) { below.Add(new Folder { Name = e.Name, Parent = folder }); continue; }
                string file = path + "\\" + e.Name;
                long size = Walker.SizeOnDisk(file, e);
                folder.Size += size;
                folder.Files++;
                if (size >= LargeFile)
                    lock (LargestFiles)
                        LargestFiles.Add(new BigFile { Path = file, Size = size, Modified = DateTime.FromFileTime(e.Written) });
            }
            Interlocked.Add(ref bytes, folder.Size);
            Interlocked.Add(ref files, folder.Files);

            if (depth < 4 && below.Count > 1) Parallel.ForEach(below, options, f => Walk(f, path + "\\" + f.Name, depth + 1));
            else foreach (Folder f in below) Walk(f, path + "\\" + f.Name, depth + 1);

            foreach (Folder f in below)
            {
                folder.Size += f.Size;
                folder.Files += f.Files;
            }
            folder.Folders = below.Where(f => f.Size >= SmallFolder || f.Unreadable).OrderByDescending(f => f.Size).ToList();
        }
    }
}
