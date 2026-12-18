using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RigTune
{
    struct FileEntry
    {
        public string Name;
        public uint Attributes, Tag;
        public long Size;
        /// <summary>The later of created and last written, as a UTC file time.</summary>
        public long Newest, Written;

        public bool IsDirectory { get { return (Attributes & Native.AttrDirectory) != 0; } }
        public bool IsReparse { get { return (Attributes & Native.AttrReparse) != 0; } }

        /// <summary>A junction or symbolic link, as opposed to a cloud placeholder or a compressed system file.</summary>
        public bool IsLink { get { return IsReparse && (Tag == Native.TagMountPoint || Tag == Native.TagSymlink); } }
    }

    static class Walker
    {
        const uint SizeNeedsCheck = Native.AttrSparse | Native.AttrCompressed | Native.AttrOffline | Native.AttrRecallOnOpen | Native.AttrRecallOnData;

        /// <summary>Lists one folder. Returns 0, or the Windows error when it can't be read.</summary>
        public static int List(string dir, List<FileEntry> into)
        {
            Native.FindData d;
            IntPtr h = Native.FindFirstFileExW(Native.LongPath(dir.TrimEnd('\\')) + "\\*", 1, out d, 0, IntPtr.Zero, 2);
            if (h == (IntPtr)(-1))
            {
                int error = Marshal.GetLastWin32Error();
                return error == 2 ? 0 : error;
            }
            try
            {
                do
                {
                    if (d.Name == "." || d.Name == "..") continue;
                    var e = new FileEntry();
                    e.Name = d.Name;
                    e.Attributes = d.Attributes;
                    e.Tag = d.Tag;
                    e.Size = ((long)d.SizeHigh << 32) | d.SizeLow;
                    long created = ((long)d.CreatedHigh << 32) | d.CreatedLow;
                    e.Written = ((long)d.WrittenHigh << 32) | d.WrittenLow;
                    e.Newest = Math.Max(created, e.Written);
                    into.Add(e);
                }
                while (Native.FindNextFileW(h, out d));
            }
            finally { Native.FindClose(h); }
            return 0;
        }

        /// <summary>Space the file really takes: compressed, sparse and online-only files are smaller than they look.</summary>
        public static long SizeOnDisk(string path, FileEntry e)
        {
            if ((e.Attributes & SizeNeedsCheck) == 0) return e.Size;
            uint high;
            uint low = Native.GetCompressedFileSizeW(Native.LongPath(path), out high);
            if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0) return e.Size;
            return ((long)high << 32) | low;
        }
    }

    enum DeleteResult { Deleted, InUse, Denied, Gone, Outside, NotEmpty, Failed }

    static class SafeDelete
    {
        /// <summary>
        /// Deletes one file or empty folder, but only if it really lives under <paramref name="realRoot"/>.
        /// The check and the deletion use the same open handle, so swapping a folder for a link in between
        /// can't redirect the deletion somewhere else. A file another program has open is left alone.
        /// </summary>
        public static DeleteResult Item(string path, string realRoot, bool directory)
        {
            uint share = directory ? 7u : 0u; // files: ask for exclusive access, which fails when the file is in use
            using (SafeFileHandle h = Native.CreateFileW(Native.LongPath(path), Native.AccessDelete | Native.AccessReadAttributes, share,
                IntPtr.Zero, Native.OpenExisting, Native.FlagOpenReparsePoint | Native.FlagBackupSemantics, IntPtr.Zero))
            {
                if (h.IsInvalid) return Explain(Marshal.GetLastWin32Error());
                string real = Native.FinalPath(h);
                if (real == null || !IsInside(real, realRoot)) return DeleteResult.Outside;

                uint flags = 0x1 | 0x10; // delete, even when marked read-only
                if (Native.SetFileInformationByHandle(h, 21, ref flags, 4)) return DeleteResult.Deleted;
                int error = Marshal.GetLastWin32Error();
                if (error == 1 || error == 50 || error == 87) // drive formats without the newer call
                {
                    uint delete = 1;
                    if (Native.SetFileInformationByHandle(h, 4, ref delete, 4)) return DeleteResult.Deleted;
                    error = Marshal.GetLastWin32Error();
                }
                return Explain(error);
            }
        }

        static DeleteResult Explain(int error)
        {
            switch (error)
            {
                case 2: case 3: return DeleteResult.Gone;
                case 5: case 1314: return DeleteResult.Denied;
                case 32: case 33: case 1224: return DeleteResult.InUse;
                case 145: return DeleteResult.NotEmpty;
                default: return DeleteResult.Failed;
            }
        }

        public static bool IsInside(string path, string root)
        {
            return path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Refuses to clean a folder that is, or contains, something that matters. The list of folders to clean
        /// is fixed, but %TEMP% can be pointed anywhere and folders can be links.
        /// </summary>
        public static bool IsSafeRoot(string realPath)
        {
            if (string.IsNullOrEmpty(realPath)) return false;
            string p = realPath.TrimEnd('\\');
            if (p.Length <= 2 || p.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            foreach (string keep in Protected())
            {
                string k = keep.TrimEnd('\\');
                if (k.Length == 0) continue;
                if (string.Equals(k, p, StringComparison.OrdinalIgnoreCase) || IsInside(k, p)) return false;
            }
            return true;
        }

        static IEnumerable<string> Protected()
        {
            foreach (Environment.SpecialFolder f in new[]
            {
                Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
                Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos
            })
                yield return Environment.GetFolderPath(f);
            yield return Native.DownloadsFolder() ?? "";
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow");
            yield return Env.DataDir;
        }
    }
}
