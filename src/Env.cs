using System;
using System.Globalization;
using System.IO;
using System.Security.Principal;

namespace RigTune
{
    /// <summary>
    /// Where RigTune reads and writes. The tests point these at scratch folders and a scratch
    /// registry key, so the same code runs without touching the real PC.
    /// </summary>
    static class Env
    {
        public static string UserHivePrefix = null;
        public static string MachineHivePrefix = null;

        public static string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        public static string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        public static string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static string Temp = Path.GetTempPath().TrimEnd('\\');
        public static string SystemDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigTune");

        public static bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        public static string Sid = WindowsIdentity.GetCurrent().User.Value;

        /// <summary>Elevated with a different account, so "current user" settings would belong to the wrong person.</summary>
        public static bool OtherUser;

        /// <summary>Started inside another app's private copy of the registry, so changes would not reach Windows.</summary>
        public static bool PrivateCopy;

        /// <summary>Why a change can't be made right now, or null when it can.</summary>
        public static string Blocked(bool needsAdmin, bool userScope)
        {
            if (PrivateCopy) return "Reopen RigTune normally to change this";
            if (needsAdmin && !IsAdmin) return "Needs administrator";
            if (userScope && OtherUser) return "Open RigTune without administrator to change this";
            return null;
        }
    }

    static class Log
    {
        static readonly object Gate = new object();

        public static string FilePath { get { return Path.Combine(Env.DataDir, "log.txt"); } }

        public static void Write(string text)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Env.DataDir);
                    File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + Environment.NewLine);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    static class Fmt
    {
        public static string Bytes(long b)
        {
            if (b < 0) b = 0;
            if (b >= 1L << 40) return (b / 1099511627776.0).ToString("0.00") + " TB";
            if (b >= 1L << 30)
            {
                double g = b / 1073741824.0;
                return g.ToString(g >= 100 ? "0" : "0.0") + " GB";
            }
            if (b >= 1L << 20) return (b / 1048576.0).ToString("0") + " MB";
            if (b >= 1L << 10) return (b / 1024.0).ToString("0") + " KB";
            return b + " bytes";
        }

        public static string Count(long n, string one, string many)
        {
            return n.ToString("N0") + " " + (n == 1 ? one : many);
        }

        public static string Ago(DateTime local)
        {
            int days = (int)(DateTime.Now.Date - local.Date).TotalDays;
            if (days <= 0) return "today";
            if (days == 1) return "yesterday";
            return days + " days ago";
        }
    }
}
